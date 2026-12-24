// HTTP load check for parallel maximum-size evidence uploads against a disposable stack.
// Run on the Docker host after auth-flow.mjs has seeded that stack; usage is in README.md.
import assert from "node:assert/strict";
import { execFileSync, spawn } from "node:child_process";
import crypto from "node:crypto";
import { totp } from "./totp.mjs";

function required(name) {
    const value = process.env[name];
    if (!value) throw new Error(`${name} is required.`);
    return value;
}

const baseUrl = required("CARBON_LOAD_BASE_URL");
const app = required("CARBON_LOAD_APP_CONTAINER");
const database = required("CARBON_LOAD_DB_CONTAINER");
const scanner = required("CARBON_LOAD_SCANNER_CONTAINER");
const storage = required("CARBON_LOAD_STORAGE_CONTAINER");
const databaseUser = process.env.CARBON_LOAD_DB_USER ?? "carbon_app";
const databaseName = process.env.CARBON_LOAD_DB_NAME ?? "carbon_footprint";
const bucket = process.env.CARBON_LOAD_BUCKET ?? "carbon-e2e-evidence";
const parallel = Number(process.env.CARBON_LOAD_PARALLEL ?? 16);
const rounds = Number(process.env.CARBON_LOAD_ROUNDS ?? 5);
const memoryLimitMiB = Number(process.env.CARBON_LOAD_MAX_MEMORY_MIB ?? 768);
const maximumFileBytes = 10 * 1024 * 1024;
const password = "carbon1";
assert(parallel >= 3 && parallel <= 16, "CARBON_LOAD_PARALLEL must be between 3 and 16.");

const docker = (...args) => execFileSync("docker", args, { encoding: "utf8", maxBuffer: 32 * 1024 * 1024 }).trim();
const sql = (query) => docker("exec", database, "psql", "-U", databaseUser, "-d", databaseName, "-At", "-v", "ON_ERROR_STOP=1", "-c", query)
    .split("\n").filter(Boolean).map((line) => line.split("|"));
const sha256 = (bytes) => crypto.createHash("sha256").update(bytes).digest("hex");
const sleep = (milliseconds) => new Promise((resolve) => setTimeout(resolve, milliseconds));
const decode = (html) => html.replace(/&#x([0-9A-F]+);/gi, (_, hex) => String.fromCodePoint(Number.parseInt(hex, 16)));

const cookies = new Map();
async function request(path, { method = "GET", body } = {}) {
    const response = await fetch(new URL(path, baseUrl), {
        method,
        body,
        redirect: "manual",
        headers: { cookie: [...cookies].map(([name, value]) => `${name}=${value}`).join("; ") },
        signal: AbortSignal.timeout(100_000)
    });
    for (const header of response.headers.getSetCookie()) {
        const pair = header.split(";", 1)[0];
        const split = pair.indexOf("=");
        const value = pair.slice(split + 1);
        if (value) cookies.set(pair.slice(0, split), value);
        else cookies.delete(pair.slice(0, split));
    }
    return response;
}

async function token(path) {
    const response = await request(path);
    assert.equal(response.status, 200, `GET ${path} returned ${response.status}.`);
    const match = (await response.text()).match(/name="__RequestVerificationToken" type="hidden" value="([^"]+)"/);
    assert(match, `GET ${path} has no antiforgery token.`);
    return match[1];
}

const [target] = sql(`SELECT a.id, p.organization_id, u.email, t.value
    FROM app.activity_data_versions a
    JOIN app.inventory_project_versions p ON p.id = a.inventory_project_version_id
    JOIN app.organization_memberships m ON m.organization_id = p.organization_id
    JOIN identity.users u ON u.id = m.user_id
    JOIN identity.user_tokens t ON t.user_id = u.id AND t.name = 'AuthenticatorKey'
    WHERE p.workflow_status = 'Draft' AND a.retired_at IS NULL AND u.email LIKE 'carbon-e2e-%@example.test'
    ORDER BY u.email DESC LIMIT 1`);
assert(target, "No editable activity of an auth-flow.mjs user was found.");
const [activityId, organizationId, email, sharedKey] = target;

async function signIn() {
    const post = async (path, fields) => {
        const form = new URLSearchParams({ ...fields, __RequestVerificationToken: await token(path) });
        const response = await request(path, { method: "POST", body: form });
        assert.equal(response.status, 302, `POST ${path} returned ${response.status}.`);
        return response.headers.get("location");
    };
    const challenge = await post("/Identity/Account/Login", { "Input.Identifier": email, "Input.Password": password });
    assert(challenge.includes("LoginWith2fa"), `Password login went to ${challenge}.`);
    await post(challenge, { "Input.TwoFactorCode": totp(sharedKey) });
}

const evidencePage = `/Evidence?targetType=Activity&targetId=${activityId}`;
let antiforgery;

async function upload(size) {
    const bytes = crypto.randomBytes(size);
    const form = new FormData();
    form.set("__RequestVerificationToken", antiforgery);
    form.set("evidenceCategory", "Invoice");
    form.set("evidenceFile", new Blob([bytes], { type: "application/octet-stream" }), `load-${crypto.randomUUID()}.bin`);
    const started = performance.now();
    const result = { hash: sha256(bytes) };
    try {
        const response = await request(`${evidencePage}&handler=Upload`, { method: "POST", body: form });
        const text = decode(await response.text());
        result.status = response.status;
        if (response.status === 302) result.outcome = "accepted";
        else if (response.status === 503 && response.headers.get("retry-after")) result.outcome = "busy";
        else if (response.status === 200 && text.includes("檔案大小不得超過")) result.outcome = "tooLarge";
        else if (response.status === 200 && text.includes("處理逾時")) result.outcome = "timedOut";
        else result.outcome = `unexpected HTTP ${response.status}`;
    } catch (error) {
        result.outcome = `transport ${error.cause?.code ?? error.name}`;
    }
    result.seconds = (performance.now() - started) / 1000;
    return result;
}

const wave = (count) => Promise.all(Array.from({ length: count }, () => upload(maximumFileBytes)));

function summarize(name, results) {
    const outcomes = {};
    for (const result of results) {
        const entry = (outcomes[result.outcome] ??= { count: 0, minSeconds: Infinity, maxSeconds: 0 });
        entry.count += 1;
        entry.minSeconds = Math.min(entry.minSeconds, Number(result.seconds.toFixed(2)));
        entry.maxSeconds = Math.max(entry.maxSeconds, Number(result.seconds.toFixed(2)));
    }
    console.log(JSON.stringify({ phase: name, requests: results.length, outcomes }));
}

const storedState = () => sql(`SELECT v.id, v.sha256, v.object_key, v.size_bytes, count(l.id)
    FROM app.evidence_document_versions v
    LEFT JOIN app.evidence_links l ON l.document_version_id = v.id AND l.removed_at IS NULL
    WHERE v.organization_id = '${organizationId}' GROUP BY v.id`);

const samples = [];
let paused = false;
let finished = false;
const liveness = [];
const stats = spawn("docker", ["stats", "--format", "{{.MemUsage}}", app]);
stats.stdout.on("data", (chunk) => {
    for (const [, value, unit] of String(chunk).matchAll(/([\d.]+)(KiB|MiB|GiB) \//g)) {
        samples.push(Number(value) * { KiB: 1 / 1024, MiB: 1, GiB: 1024 }[unit]);
    }
});

const started = performance.now();
let probe;
try {
    await signIn();
    antiforgery = await token(evidencePage);
    const before = new Set(storedState().map(([id]) => id));
    probe = (async () => {
        while (!finished) {
            try {
                const response = await fetch(new URL("/health/live", baseUrl), { signal: AbortSignal.timeout(5_000) });
                liveness.push(response.status);
            } catch (error) {
                liveness.push(error.name);
            }
            await sleep(500);
        }
    })();
    await sleep(3_000);
    const idleMiB = samples.at(-1);

    const all = [];
    const baseline = [await upload(maximumFileBytes), await upload(maximumFileBytes + 1)];
    summarize("baseline", baseline);
    all.push(...baseline);
    assert.deepEqual(baseline.map((item) => item.outcome), ["accepted", "tooLarge"]);

    const burst = [];
    for (let round = 0; round < rounds; round += 1) burst.push(...await wave(parallel));
    summarize("burst", burst);
    all.push(...burst);

    docker("pause", scanner);
    paused = true;
    const held = wave(parallel);
    await sleep(3_000);
    const whileHeld = await wave(parallel);
    const readyWhilePaused = (await fetch(new URL("/health/ready", baseUrl), { signal: AbortSignal.timeout(30_000) })).status;
    const heldResults = await held;
    docker("unpause", scanner);
    paused = false;
    summarize("scannerPaused.first", heldResults);
    summarize("scannerPaused.second", whileHeld);
    all.push(...heldResults, ...whileHeld);
    assert(heldResults.every((item) => ["timedOut", "busy"].includes(item.outcome)), "A paused scan produced another outcome.");
    assert(whileHeld.every((item) => item.outcome === "busy"), "Admission let an upload in while every slot was held.");

    for (let attempt = 0; attempt < 30; attempt += 1) {
        if ((await fetch(new URL("/health/ready", baseUrl))).ok) break;
        await sleep(2_000);
    }
    const recovery = [await upload(maximumFileBytes)];
    summarize("recovery", recovery);
    all.push(...recovery);
    assert.equal(recovery[0].outcome, "accepted");

    const unexpected = all.filter((item) => !["accepted", "busy", "tooLarge", "timedOut"].includes(item.outcome));
    assert.equal(unexpected.length, 0, `Unexpected responses: ${unexpected.map((item) => item.outcome).join(", ")}`);
    assert(burst.some((item) => item.outcome === "accepted") && burst.some((item) => item.outcome === "busy"),
        "The burst did not exceed the concurrency limit.");

    // Database rows are exactly the accepted uploads, each linked once.
    const accepted = all.filter((item) => item.outcome === "accepted");
    const rows = storedState();
    const added = rows.filter(([id]) => !before.has(id));
    assert.deepEqual(added.map(([, hash]) => hash).sort(), accepted.map((item) => item.hash).sort());
    assert(added.every(([, , , size, links]) => Number(size) === maximumFileBytes && links === "1"));

    // Stored objects are exactly the database rows, including no orphan from a failed upload.
    const listing = JSON.parse(docker("exec", storage, "wget", "-qO-", "--header", "Accept: application/json",
        `http://localhost:8888/buckets/${bucket}/organizations/${organizationId.replaceAll("-", "")}/evidence/?limit=10000`));
    assert.deepEqual(
        listing.Entries.map((entry) => entry.FullPath.replace(`/buckets/${bucket}/`, "")).sort(),
        [...new Set([
            ...rows.map(([, , key]) => key),
            ...sql(`SELECT original_document_object_key FROM app.pcr_versions
                WHERE organization_id = '${organizationId}' AND original_document_object_key <> ''`).map(([key]) => key)
        ])].sort());

    // Object bytes match the recorded SHA-256, read back through the application's download handler.
    antiforgery = await token(evidencePage);
    for (const [id, hash] of added) {
        const response = await request(`${evidencePage}&handler=Download`, {
            method: "POST",
            body: new URLSearchParams({ documentVersionId: id, __RequestVerificationToken: antiforgery })
        });
        assert.equal(response.status, 200, `Download returned ${response.status}.`);
        assert.equal(sha256(Buffer.from(await response.arrayBuffer())), hash, "Stored bytes differ from the recorded SHA-256.");
    }

    const quarantined = docker("exec", app, "sh", "-c", "ls -A /tmp/carbon-evidence-quarantine; ls /tmp | grep -i '^ASPNETCORE_' || true");
    assert.equal(quarantined, "", `Temporary upload files remain: ${quarantined}`);

    finished = true;
    await probe;
    const peakMiB = Math.max(...samples);
    const settledMiB = samples.at(-1);
    console.log(JSON.stringify({
        requests: all.length,
        accepted: accepted.length,
        objectsVerified: added.length,
        livenessProbes: liveness.length,
        livenessFailures: liveness.filter((status) => status !== 200).length,
        readyWhilePaused,
        memoryMiB: { idle: idleMiB, peak: peakMiB, end: settledMiB, limit: memoryLimitMiB, samples: samples.length },
        seconds: Math.round((performance.now() - started) / 1000)
    }));
    assert(liveness.every((status) => status === 200), "Liveness failed during the run.");
    assert.equal(readyWhilePaused, 503, "Readiness did not report the paused scanner.");
    assert(samples.length > 10 && peakMiB < memoryLimitMiB, `Application memory reached ${peakMiB} MiB.`);
    console.log("EVIDENCE_UPLOAD_LOAD=PASS");
} finally {
    finished = true;
    if (paused) docker("unpause", scanner);
    stats.kill();
    await probe;
}
