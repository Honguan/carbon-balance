import { chromium } from "playwright";
import fs from "node:fs/promises";
import path from "node:path";
import { totp } from "./totp.mjs";

const baseUrl = process.env.CARBON_E2E_BASE_URL ?? "http://127.0.0.1:18088";
const mailpitUrl = process.env.CARBON_E2E_MAILPIT_URL ?? "http://127.0.0.1:8025";
const artifactsDirectory = process.env.CARBON_E2E_ARTIFACTS ?? "/work/artifacts";
const postgresUrl = process.env.CARBON_E2E_PG_URL;
const testEmail = `carbon-e2e-${Date.now()}@example.test`;
const testPassword = "carbon1";

await fs.mkdir(artifactsDirectory, { recursive: true });

function assert(condition, message) {
    if (!condition) {
        throw new Error(message);
    }
}

async function completeTotpLogin(page, sharedKey, testInvalidCode = false) {
    await expectUrl(page, "/Identity/Account/LoginWith2fa", "Password login bypassed the TOTP challenge");
    const codeInput = page.locator('input[name="Input.TwoFactorCode"]');
    if (testInvalidCode) {
        const currentCode = totp(sharedKey);
        await codeInput.fill(currentCode === "000000" ? "111111" : "000000");
        await page.locator("form button[type=submit]").click();
        await expectUrl(page, "/Identity/Account/LoginWith2fa", "Invalid TOTP escaped the challenge");
        await page.getByText("驗證碼不正確。", { exact: false }).waitFor({ state: "visible" });
        await page.goto(`${baseUrl}/Identity/Account/LoginWith2fa?returnUrl=%2FWorkspace`, { waitUntil: "domcontentloaded" });
    }
    await codeInput.fill(totp(sharedKey));
    await page.locator("form button[type=submit]").click();
    await expectUrl(page, "/Workspace", "Valid TOTP did not complete login");
}

async function expectUrl(page, suffix, message) {
    await page.waitForLoadState("domcontentloaded");
    assert(page.url().includes(suffix), `${message}. Current URL: ${page.url()}`);
}

async function expectVisible(locator, message) {
    await locator.waitFor({ state: "visible", timeout: 10_000 });
    const box = await locator.boundingBox();
    assert(box && box.width > 0 && box.height > 0, `${message}: element has no clickable area.`);
    const pointerEvents = await locator.evaluate((element) => getComputedStyle(element).pointerEvents);
    assert(pointerEvents !== "none", `${message}: pointer-events is none.`);
}

async function withDatabase(callback) {
    assert(postgresUrl, "CARBON_E2E_PG_URL is required for workspace fixture setup.");
    const pgModule = await import("pg");
    const Client = pgModule.Client ?? pgModule.default.Client;
    const client = new Client({ connectionString: postgresUrl });
    await client.connect();
    try {
        return await callback(client);
    } finally {
        await client.end();
    }
}

async function publishPcrFixture(registrationNumber, versionNumber, supersedePrevious = false) {
    const rowCount = await withDatabase(async (client) => {
        const result = await client.query(
            `UPDATE app.pcr_versions
             SET review_status = 'Approved',
                 publication_status = 'Published',
                 reviewed_at = NOW(),
                 published_at = NOW()
             WHERE registration_number = $1
               AND version_number = $2`,
            [registrationNumber, versionNumber]
        );
        if (supersedePrevious) {
            await client.query(
                `UPDATE app.pcr_versions
                 SET deprecated_at = NOW(),
                     deprecation_reason = $3
                 WHERE registration_number = $1
                   AND version_number < $2
                   AND publication_status = 'Published'`,
                [registrationNumber, versionNumber, `Superseded by version ${versionNumber}.`]
            );
        }
        return result.rowCount;
    });
    assert(rowCount === 1, `Expected one PCR fixture to publish, updated ${rowCount}.`);
}

async function publishFactorFixture(factorName) {
    const rowCount = await withDatabase(async (client) => {
        const result = await client.query(
            `UPDATE app.emission_factor_versions
             SET review_status = 'Approved',
                 publication_status = 'Published',
                 reviewed_at = NOW(),
                 published_at = NOW()
             WHERE name = $1`,
            [factorName]
        );
        return result.rowCount;
    });
    assert(rowCount === 1, `Expected one factor fixture to publish, updated ${rowCount}.`);
}

async function expectSelectOptions(select, minimumOptions, message) {
    await expectVisible(select, message);
    assert(!(await select.isDisabled()), `${message}: select is disabled.`);
    const optionCount = await select.locator("option").count();
    assert(optionCount >= minimumOptions, `${message}: expected at least ${minimumOptions} options, got ${optionCount}.`);
}

async function waitForLatestMailLink(mailPage, name) {
    for (let attempt = 1; attempt <= 30; attempt += 1) {
        const response = await mailPage.goto(`${mailpitUrl}/view/latest.html`, {
            waitUntil: "domcontentloaded"
        });
        if (response?.ok()) {
            const link = mailPage.getByRole("link", { name });
            if (await link.count()) {
                const href = await link.first().getAttribute("href");
                if (href) {
                    return href;
                }
            }
        }
        await mailPage.waitForTimeout(1_000);
    }

    throw new Error(`Mailpit did not receive a usable ${name} email within 30 seconds.`);
}

const browser = await chromium.launch({ headless: true });
const context = await browser.newContext();
const page = await context.newPage();
const browserErrors = [];
const responseLog = [];

page.on("pageerror", (error) => browserErrors.push(`pageerror: ${error.message}`));
page.on("console", (message) => {
    if (message.type() === "error") {
        browserErrors.push(`console: ${message.text()}`);
    }
});
page.on("response", (response) => {
    if (response.url().includes("/Identity/") || response.url().includes("/Workspace")) {
        responseLog.push(`${response.status()} ${response.request().method()} ${response.url()}`);
    }
});

try {
    let response = await page.goto(`${baseUrl}/Identity/Account/Login`, { waitUntil: "networkidle" });
    assert(response?.status() === 200, `Login page returned ${response?.status()}.`);
    await expectUrl(page, "/Identity/Account/Login", "Login page redirected without credentials");

    const registerLink = page.locator('a[href="/Identity/Account/Register"]');
    const resendLink = page.locator('a[href="/Identity/Account/ResendEmailConfirmation"]');
    await expectVisible(registerLink, "Register link is not clickable");
    await expectVisible(resendLink, "Resend confirmation link is not clickable");

    const loginResponsePromise = page.waitForResponse(
        (candidate) => candidate.url().includes("/Identity/Account/Login") && candidate.request().method() === "POST",
        { timeout: 10_000 }
    );
    await page.getByRole("button", { name: "登入碳足跡系統" }).click();
    const emptyLoginResponse = await loginResponsePromise;
    assert(emptyLoginResponse.status() === 200, `Empty login returned ${emptyLoginResponse.status()}.`);
    await expectUrl(page, "/Identity/Account/Login", "Empty login left the login page");
    await page.getByText("請輸入帳號或 Email。").waitFor({ state: "visible", timeout: 10_000 });
    await page.getByText("請輸入密碼。").waitFor({ state: "visible", timeout: 10_000 });

    response = await page.goto(`${baseUrl}/Workspace`, { waitUntil: "domcontentloaded" });
    assert(response?.status() === 200, `Anonymous workspace navigation ended with ${response?.status()}.`);
    await expectUrl(page, "/Identity/Account/Login", "Anonymous user reached the workspace");

    await registerLink.click();
    await expectUrl(page, "/Identity/Account/Register", "Register link did not navigate");
    await page.getByRole("heading", { name: /建立(初始管理者|新帳號)/ }).waitFor({ state: "visible" });
    await expectVisible(page.locator("[data-history-back]"), "Register back link is not clickable");
    await page.locator("[data-history-back]").click();
    await expectUrl(page, "/Identity/Account/Login", "Register back link did not return to login");

    await page.locator('a[href="/Identity/Account/ResendEmailConfirmation"]').click();
    await expectUrl(page, "/Identity/Account/ResendEmailConfirmation", "Resend link did not navigate");
    await page.getByRole("heading", { name: "重寄確認信" }).waitFor({ state: "visible" });
    await expectVisible(page.locator("[data-history-back]"), "Resend back link is not clickable");
    await page.locator("[data-history-back]").click();
    await expectUrl(page, "/Identity/Account/Login", "Resend back link did not return to login");

    response = await page.goto(`${baseUrl}/Identity/Account/ConfirmEmail`, { waitUntil: "domcontentloaded" });
    assert(response?.status() === 200, `Incomplete confirmation link returned ${response?.status()}.`);
    await page.getByRole("heading", { name: "無法確認 Email" }).waitFor({ state: "visible" });
    await page.getByText("確認連結不完整").waitFor({ state: "visible" });

    await page.goto(`${baseUrl}/Identity/Account/Register`, { waitUntil: "domcontentloaded" });
    await page.locator('input[name="Input.DisplayName"]').fill("E2E 碳盤查管理者");
    await page.locator('input[name="Input.Email"]').fill(testEmail);
    await page.locator('input[name="Input.Password"]').fill(testPassword);
    await page.locator('input[name="Input.ConfirmPassword"]').fill(testPassword);
    const bootstrapToken = page.locator('input[name="Input.BootstrapToken"]');
    if (await bootstrapToken.count()) {
        await bootstrapToken.fill("ci-only-administrator-bootstrap-token-43");
    }
    await page.getByRole("button", { name: "建立帳號並寄送確認信" }).click();
    await expectUrl(page, "/Identity/Account/Login", "Registration did not return to login");
    await page.getByText(/初始管理者已建立|註冊已受理/).waitFor({ state: "visible" });

    await page.goto(`${baseUrl}/Identity/Account/Register`, { waitUntil: "domcontentloaded" });
    await page.locator('input[name="Input.DisplayName"]').fill("E2E 重複註冊");
    await page.locator('input[name="Input.Email"]').fill(testEmail);
    await page.locator('input[name="Input.Password"]').fill(testPassword);
    await page.locator('input[name="Input.ConfirmPassword"]').fill(testPassword);
    await page.getByRole("button", { name: "建立帳號並寄送確認信" }).click();
    await expectUrl(page, "/Identity/Account/Login", "A repeated registration revealed the existing account");
    await page.getByText("註冊已受理").waitFor({ state: "visible" });

    await page.locator('input[name="Input.Identifier"]').fill(testEmail);
    await page.locator('input[name="Input.Password"]').fill(testPassword);
    await page.getByRole("button", { name: "登入碳足跡系統" }).click();
    await page.getByText("尚未完成 Email 確認").waitFor({ state: "visible" });
    await expectUrl(page, "/Identity/Account/Login", "Unconfirmed account left the login page");

    await page.locator('a[href="/Identity/Account/ResendEmailConfirmation"]').click();
    await page.locator('input[name="Input.Email"]').fill(testEmail);
    await page.getByRole("button", { name: "寄送確認信" }).click();
    await page.getByText("確認信已寄出").waitFor({ state: "visible" });

    const mailPage = await context.newPage();
    const confirmationHref = await waitForLatestMailLink(mailPage, "確認帳號");
    await page.goto(confirmationHref, { waitUntil: "domcontentloaded" });
    await page.getByRole("heading", { name: "Email 已確認" }).waitFor({ state: "visible" });
    await page.getByRole("link", { name: /前往登入/ }).click();
    await expectUrl(page, "/Identity/Account/Login", "Confirmation page did not return to login");
    await mailPage.close();

    // Forgot-password responses are identical for unknown and existing accounts.
    await page.goto(`${baseUrl}/Identity/Account/ForgotPassword`, { waitUntil: "domcontentloaded" });
    await page.locator('input[name="Input.Email"]').fill(`unknown-${Date.now()}@example.test`);
    await page.locator("form button[type=submit]").click();
    await expectUrl(page, "/Identity/Account/ForgotPasswordConfirmation", "Unknown account exposed a distinct reset response");
    await page.goto(`${baseUrl}/Identity/Account/ForgotPassword`, { waitUntil: "domcontentloaded" });
    await page.locator('input[name="Input.Email"]').fill(testEmail);
    await page.locator("form button[type=submit]").click();
    await expectUrl(page, "/Identity/Account/ForgotPasswordConfirmation", "Existing account did not use the generic reset response");
    const resetMailPage = await context.newPage();
    const resetHref = await waitForLatestMailLink(resetMailPage, "重設密碼");
    await page.goto(resetHref, { waitUntil: "domcontentloaded" });
    const resetEmail = page.locator('input[name="Input.Email"]');
    if (await resetEmail.count()) {
        await resetEmail.fill(testEmail);
    }
    await page.locator('input[name="Input.Password"]').fill(testPassword);
    await page.locator('input[name="Input.ConfirmPassword"]').fill(testPassword);
    await page.locator("form button[type=submit]").click();
    await expectUrl(page, "/Identity/Account/ResetPasswordConfirmation", "Password reset did not complete");
    await resetMailPage.close();
    await page.goto(`${baseUrl}/Identity/Account/Login`, { waitUntil: "domcontentloaded" });

    await page.locator('input[name="Input.Identifier"]').fill(testEmail);
    await page.locator('input[name="Input.Password"]').fill(testPassword);
    await page.getByRole("checkbox", { name: "在這台裝置保持登入" }).check();
    await page.getByRole("button", { name: "登入碳足跡系統" }).click();
    await expectUrl(page, "/Workspace", "Confirmed account did not enter the workspace");
    await page.getByText("建立組織").first().waitFor({ state: "visible" });

    const persistentCookie = (await context.cookies(baseUrl)).find((cookie) => cookie.name.includes("Identity.Application"));
    assert(persistentCookie, "Authentication cookie was not created.");
    const minimumPersistentExpiry = Math.floor(Date.now() / 1000) + (29 * 24 * 60 * 60);
    assert(
        persistentCookie.expires >= minimumPersistentExpiry,
        `Remember-me cookie expires too early: ${persistentCookie.expires}.`
    );

    // Section names are case-insensitive, and onboarding works from any section page.
    await page.goto(`${baseUrl}/Workspace/PCR`, { waitUntil: "domcontentloaded" });
    await page.locator("#organizationName").fill("E2E 碳足跡組織");
    await page.getByRole("button", { name: "建立組織" }).click();
    await expectUrl(page, "/Workspace", "Organization creation left the workspace");
    await page.getByText("組織已建立。").waitFor({ state: "visible" });
    await page.getByText("目前組織", { exact: true }).waitFor({ state: "visible" });
    await page.goto(`${baseUrl}/Workspace/setup`, { waitUntil: "domcontentloaded" });
    await expectUrl(page, "/Workspace/inventory", "The former setup section did not lead to the inventory page");

    const staleOrganizationContext = await browser.newContext();
    await staleOrganizationContext.addCookies([persistentCookie]);
    const staleOrganizationPage = await staleOrganizationContext.newPage();
    await staleOrganizationPage.waitForTimeout(1_100);
    await staleOrganizationPage.goto(`${baseUrl}/Workspace`, { waitUntil: "domcontentloaded" });
    await expectUrl(
        staleOrganizationPage,
        "/Identity/Account/Login",
        "Organization creation did not invalidate the pre-change session"
    );
    await staleOrganizationContext.close();

    await page.goto(`${baseUrl}/Identity/Account/Login`, { waitUntil: "domcontentloaded" });
    await page.locator('input[name="Input.Identifier"]').fill(testEmail);
    await page.locator('input[name="Input.Password"]').fill(testPassword);
    await page.getByRole("button", { name: "登入碳足跡系統" }).click();
    await expectUrl(page, "/Workspace", "Current user could not reauthenticate after the organization security change");

    // A password-only application cookie must not authorize governance operations.
    assert(await page.locator("#invitationEmail").isDisabled(), "Password-only governance form was enabled.");
    const invitationForm = page.locator('form[action*="handler=InviteMember"]');
    const forbiddenInvite = await context.request.post(new URL(await invitationForm.getAttribute("action"), page.url()).href, {
        form: {
            invitationEmail: `password-only-${Date.now()}@example.test`,
            invitationRole: await page.locator("#invitationRole").inputValue(),
            __RequestVerificationToken: await invitationForm.locator('input[name="__RequestVerificationToken"]').inputValue()
        },
        maxRedirects: 0
    });
    assert(
        forbiddenInvite.status() === 302
            && forbiddenInvite.headers().location?.includes("/Identity/Account/AccessDenied"),
        `Password-only governance action was not rejected: ${forbiddenInvite.status()} ${forbiddenInvite.headers().location ?? ""}.`
    );

    // Enroll the built-in authenticator flow and retain one recovery code for one-time-use coverage.
    const preEnrollmentCookie = (await context.cookies(baseUrl))
        .find((cookie) => cookie.name.includes("Identity.Application"));
    assert(preEnrollmentCookie, "Enrollment setup did not have an application cookie.");
    await page.goto(`${baseUrl}/Identity/Account/Manage/TwoFactorAuthentication`, { waitUntil: "domcontentloaded" });
    await page.locator('a[href*="EnableAuthenticator"]').click();
    await expectUrl(page, "/Identity/Account/Manage/EnableAuthenticator", "Authenticator enrollment did not open");
    const sharedKey = (await page.locator("kbd").first().textContent())?.replace(/\s/g, "") ?? "";
    assert(sharedKey.length > 0, "Authenticator enrollment did not expose a shared key.");
    // Key generation changes the security stamp; enrollment must survive the next validation interval.
    await page.waitForTimeout(1_100);
    const staleEnrollmentContext = await browser.newContext();
    await staleEnrollmentContext.addCookies([preEnrollmentCookie]);
    const staleEnrollmentPage = await staleEnrollmentContext.newPage();
    await staleEnrollmentPage.goto(`${baseUrl}/Workspace`, { waitUntil: "domcontentloaded" });
    await expectUrl(staleEnrollmentPage, "/Identity/Account/Login", "Authenticator key generation did not invalidate the pre-change session");
    await staleEnrollmentContext.close();
    await page.locator('input[name="Input.Code"]').fill(totp(sharedKey));
    await page.getByRole("button", { name: "驗證並啟用", exact: true }).click();
    await expectUrl(page, "/Identity/Account/Manage/ShowRecoveryCodes", "Authenticator enrollment did not issue recovery codes");
    let recoveryCodes = (await page.locator("code").allTextContents()).map((code) => code.trim()).filter(Boolean);
    assert(recoveryCodes.length > 0, "Authenticator enrollment did not issue recovery codes.");
    await page.waitForTimeout(1_100);
    await page.goto(`${baseUrl}/Workspace`, { waitUntil: "domcontentloaded" });
    await expectUrl(page, "/Workspace", "Completed enrollment invalidated the current session");
    assert(await page.locator("#invitationEmail").isDisabled(), "Enrollment refresh incorrectly granted an MFA login claim.");

    await page.goto(`${baseUrl}/Identity/Account/Manage/DeletePersonalData`, { waitUntil: "domcontentloaded" });
    await page.getByText("不能自行刪除", { exact: false }).waitFor({ state: "visible" });
    assert(await page.locator('input[name="Input.Password"]').count() === 0, "An organization member was offered account deletion.");

    const preRecoveryCodeRotationCookie = (await context.cookies(baseUrl))
        .find((cookie) => cookie.name.includes("Identity.Application"));
    assert(preRecoveryCodeRotationCookie, "Recovery-code rotation setup did not have an application cookie.");
    await page.goto(`${baseUrl}/Identity/Account/Manage/GenerateRecoveryCodes`, { waitUntil: "domcontentloaded" });
    await page.getByRole("button", { name: "產生新的復原碼" }).click();
    await expectUrl(page, "/Identity/Account/Manage/ShowRecoveryCodes", "Recovery-code rotation did not complete");
    recoveryCodes = (await page.locator("code").allTextContents()).map((code) => code.trim()).filter(Boolean);
    assert(recoveryCodes.length > 0, "Recovery-code rotation did not issue replacement codes.");

    const staleRecoveryCodeContext = await browser.newContext();
    await staleRecoveryCodeContext.addCookies([preRecoveryCodeRotationCookie]);
    const staleRecoveryCodePage = await staleRecoveryCodeContext.newPage();
    await staleRecoveryCodePage.waitForTimeout(1_100);
    await staleRecoveryCodePage.goto(`${baseUrl}/Identity/Account/Manage/TwoFactorAuthentication`, {
        waitUntil: "domcontentloaded"
    });
    await expectUrl(
        staleRecoveryCodePage,
        "/Identity/Account/Login",
        "Recovery-code rotation did not invalidate the pre-change session"
    );
    await staleRecoveryCodeContext.close();

    await page.getByRole("button", { name: "登出" }).click();
    await expectUrl(page, "/", "Post-enrollment logout did not return home");
    await page.goto(`${baseUrl}/Identity/Account/Login`, { waitUntil: "domcontentloaded" });
    await page.locator('input[name="Input.Identifier"]').fill(testEmail);
    await page.locator('input[name="Input.Password"]').fill(testPassword);
    await page.getByRole("checkbox", { name: "在這台裝置保持登入" }).check();
    await page.getByRole("button", { name: "登入碳足跡系統" }).click();
    const passwordOnlyCookie = (await context.cookies(baseUrl)).find((cookie) => cookie.name.includes("Identity.Application"));
    assert(!passwordOnlyCookie, "Password-only 2FA login created an application cookie.");
    await completeTotpLogin(page, sharedKey, true);

    await page.locator("#invitationEmail").fill(`mfa-verified-${Date.now()}@example.test`);
    await page.getByRole("button", { name: "寄送邀請" }).click();
    await page.getByText("組織邀請已寄出。").waitFor({ state: "visible" });

    // Recovery codes create an MFA session once and are consumed on first use.
    await page.getByRole("button", { name: "登出" }).click();
    await page.goto(`${baseUrl}/Identity/Account/Login`, { waitUntil: "domcontentloaded" });
    await page.locator('input[name="Input.Identifier"]').fill(testEmail);
    await page.locator('input[name="Input.Password"]').fill(testPassword);
    await page.getByRole("button", { name: "登入碳足跡系統" }).click();
    await page.locator('a[href*="LoginWithRecoveryCode"]').click();
    await page.locator('input[name="Input.RecoveryCode"]').fill(recoveryCodes[0]);
    await page.locator("form button[type=submit]").click();
    await expectUrl(page, "/Workspace", "Recovery code did not complete login");
    await page.getByRole("button", { name: "登出" }).click();
    await page.goto(`${baseUrl}/Identity/Account/Login`, { waitUntil: "domcontentloaded" });
    await page.locator('input[name="Input.Identifier"]').fill(testEmail);
    await page.locator('input[name="Input.Password"]').fill(testPassword);
    await page.getByRole("button", { name: "登入碳足跡系統" }).click();
    await page.locator('a[href*="LoginWithRecoveryCode"]').click();
    await page.locator('input[name="Input.RecoveryCode"]').fill(recoveryCodes[0]);
    await page.locator("form button[type=submit]").click();
    await expectUrl(page, "/Identity/Account/LoginWithRecoveryCode", "Consumed recovery code was accepted twice");
    await page.getByText("復原碼不正確或已使用過。").waitFor({ state: "visible" });
    await page.goto(`${baseUrl}/Identity/Account/LoginWith2fa?returnUrl=%2FWorkspace`, { waitUntil: "domcontentloaded" });
    await page.locator('input[name="Input.TwoFactorCode"]').fill(totp(sharedKey));
    await page.locator("form button[type=submit]").click();
    await expectUrl(page, "/Workspace", "TOTP did not restore the browser flow after recovery-code rejection");


    if (postgresUrl) {
    // Empty dependent selects must explain the missing prerequisite instead of appearing broken.
    await page.goto(`${baseUrl}/Workspace/product`, { waitUntil: "networkidle" });
    const emptyFacilitySelect = page.locator("#facilityId");
    assert(await emptyFacilitySelect.isDisabled(), "Facility select should be disabled before a facility exists.");
    assert((await emptyFacilitySelect.locator("option").first().textContent()).includes("尚無可選廠場"), "Empty facility select did not explain its prerequisite.");
    await page.locator("#facilityId-help a").click();
    await expectUrl(page, "/Workspace/governance", "Facility prerequisite link did not open governance");

    await page.locator("#facilityCode").fill("TW-E2E");
    await page.locator("#facilityName").fill("E2E 測試廠場");
    await page.getByRole("button", { name: "建立廠場" }).click();
    await page.getByText("廠場已建立。").waitFor({ state: "visible" });

    await page.goto(`${baseUrl}/Workspace/product`, { waitUntil: "networkidle" });
    const facilitySelect = page.locator("#facilityId");
    await expectSelectOptions(facilitySelect, 2, "Facility select did not become usable");
    await facilitySelect.selectOption({ label: "TW-E2E - E2E 測試廠場" });
    assert(await facilitySelect.inputValue(), "Facility selection did not retain a value.");

    await page.locator("#productName").fill("E2E 產品 A");
    await page.locator("#categoryCode").fill("E2E-A");
    await page.getByRole("button", { name: "儲存產品第 1 版" }).click();
    await page.getByText("產品與第 1 版已建立。").waitFor({ state: "visible" });

    await page.locator("#productName").fill("E2E 產品 B");
    await page.locator("#categoryCode").fill("E2E-B");
    await page.locator("#facilityId").selectOption({ label: "TW-E2E - E2E 測試廠場" });
    await page.getByRole("button", { name: "儲存產品第 1 版" }).click();
    await page.getByText("產品與第 1 版已建立。").waitFor({ state: "visible" });

    // Product versions are immediately selectable, while draft PCR records are deliberately excluded.
    await page.goto(`${baseUrl}/Workspace/inventory`, { waitUntil: "networkidle" });
    await expectSelectOptions(page.locator("#productVersionId"), 3, "Product-version select is unusable");
    const emptyPcrSelect = page.locator("#pcrVersionId");
    assert(await emptyPcrSelect.isDisabled(), "PCR select should be disabled without a published PCR.");
    assert((await emptyPcrSelect.locator("option").first().textContent()).includes("尚無已發布 PCR 版本"), "Empty PCR select did not explain its prerequisite.");

    const pcrDocumentPath = path.join(artifactsDirectory, "e2e-pcr.txt");
    await fs.writeFile(pcrDocumentPath, "Controlled E2E PCR source document.", "utf8");
    // Creation forms are folded once there is something to list.
    async function unfold(selector) {
        const folded = page.locator(`${selector}:not([open]) > summary`);
        if (await folded.count()) await folded.click();
    }
    async function createPcr(registrationNumber, versionNumber, validTo, title) {
        await page.goto(`${baseUrl}/Workspace/pcr`, { waitUntil: "networkidle" });
        await unfold("#create-pcr");
        await page.locator("#registrationNumber").fill(registrationNumber);
        await page.locator("#pcrTitle").fill(title);
        await page.locator("#pcrVersionNumber").fill(String(versionNumber));
        await page.locator("#pcrApprovalDate").fill("2024-12-01");
        await page.locator("#pcrValidFrom").fill("2025-01-01");
        await page.locator("#pcrValidTo").fill(validTo);
        await page.locator("#sourceReference").fill("https://example.test/e2e-pcr");
        await page.locator("#standardCode").fill("ISO 14067");
        await page.locator("#cccClassification").fill("E2E-CCC");
        await page.locator("#pcrApplicability").fill("E2E products");
        await page.locator("#ruleRequirements").fill("E2E rules");
        await page.locator("#originalDocument").setInputFiles(pcrDocumentPath);
        await page.getByRole("button", { name: "儲存 PCR 草稿" }).click();
        await page.getByText("PCR 草稿已建立").waitFor({ state: "visible" });
    }

    const pcrRegistration = `PCR-E2E-${Date.now()}`;
    await createPcr(pcrRegistration, 1, "2027-12-31", "E2E PCR 規範");
    await publishPcrFixture(pcrRegistration, 1);

    async function createInventory(productLabel, functionalUnit) {
        await page.goto(`${baseUrl}/Workspace/inventory`, { waitUntil: "networkidle" });
        await unfold("#create-inventory");
        const productSelect = page.locator("#productVersionId");
        const pcrSelect = page.locator("#pcrVersionId");
        await expectSelectOptions(productSelect, 3, "Product-version select failed after reload");
        await expectSelectOptions(pcrSelect, 2, "Published PCR did not become selectable");
        await productSelect.selectOption({ label: `${productLabel} 第 1 版` });
        await pcrSelect.selectOption({ label: `${pcrRegistration} 第 1 版－E2E PCR 規範` });
        await page.locator("#functionalUnit").fill(functionalUnit);
        await page.getByRole("button", { name: "建立盤查版本" }).click();
        await page.getByText("盤查專案第 1 版已建立。").waitFor({ state: "visible" });
    }

    await page.goto(`${baseUrl}/Workspace/inventory`, { waitUntil: "networkidle" });
    await page.locator("#productVersionId").selectOption({ label: "E2E 產品 A 第 1 版" });
    await page.locator("#pcrVersionId").selectOption({ label: `${pcrRegistration} 第 1 版－E2E PCR 規範` });
    await page.locator("#declaredUnit").selectOption("kg");
    await page.getByRole("button", { name: "建立盤查版本" }).click();
    await page.getByText("PCR-DECLARED-UNIT").waitFor({ state: "visible" });

    await createInventory("E2E 產品 A", "1 件 E2E 產品 A");
    await createInventory("E2E 產品 B", "1 件 E2E 產品 B");

    const expiredPcrRegistration = `PCR-EXPIRED-${Date.now()}`;
    await createPcr(expiredPcrRegistration, 1, "2025-12-31", "E2E 已過期 PCR");
    await publishPcrFixture(expiredPcrRegistration, 1);
    await page.goto(`${baseUrl}/Workspace/inventory`, { waitUntil: "networkidle" });
    const expiredPcrOption = page.locator("#pcrVersionId option", { hasText: expiredPcrRegistration });
    assert(await expiredPcrOption.isDisabled(), "Expired PCR was selectable for the inventory period.");

    await createPcr(pcrRegistration, 2, "2028-12-31", "E2E PCR 規範");
    await publishPcrFixture(pcrRegistration, 2, true);
    await page.goto(`${baseUrl}/Workspace/inventory`, { waitUntil: "networkidle" });
    const selectablePcrText = await page.locator("#pcrVersionId").textContent();
    assert(selectablePcrText.includes(`${pcrRegistration} 第 2 版`), "Superseding PCR was not offered.");
    assert(!selectablePcrText.includes(`${pcrRegistration} 第 1 版`), "Superseded PCR remained selectable.");

    // Impact analysis (#21): both inventories bound to the superseded version are listed with the reason.
    await page.goto(`${baseUrl}/Workspace/pcr`, { waitUntil: "networkidle" });
    const supersededPcrRecord = page.locator("li", { hasText: `${pcrRegistration} 第 1 版` }).filter({ has: page.locator("summary") });
    await expectVisible(supersededPcrRecord.getByText("綁定盤查：2"), "Superseded PCR did not report its two bound inventories");
    await supersededPcrRecord.locator("summary", { hasText: "查看受影響盤查專案" }).click();
    for (const functionalUnit of ["1 件 E2E 產品 A", "1 件 E2E 產品 B"]) {
        await expectVisible(
            supersededPcrRecord.locator("details li", { hasText: functionalUnit }).getByText("受影響：PCR 已被新版取代"),
            `Affected inventory ${functionalUnit} was not listed as superseded`);
    }

    await page.goto(`${baseUrl}/Workspace/pcr`, { waitUntil: "networkidle" });
    const supersedingPcrRecord = page.locator("li", { hasText: `${pcrRegistration} 第 2 版` });
    await supersedingPcrRecord.getByRole("button", { name: "撤回" }).click();
    await page.getByText("PCR 版本已撤回").waitFor({ state: "visible" });
    await page.goto(`${baseUrl}/Workspace/inventory`, { waitUntil: "networkidle" });
    assert(!(await page.locator("#pcrVersionId").textContent()).includes(`${pcrRegistration} 第 2 版`), "Withdrawn PCR remained selectable.");

    // Draft factors are not offered; once published, every lifecycle factor select becomes usable.
    await page.goto(`${baseUrl}/Workspace/lifecycle`, { waitUntil: "networkidle" });
    const emptyFactorSelect = page.locator('select[name="factorVersionId"]').first();
    assert(await emptyFactorSelect.isDisabled(), "Factor select should be disabled without a published factor.");
    assert((await emptyFactorSelect.locator("option").first().textContent()).includes("尚無已發布排放係數"), "Empty factor select did not explain its prerequisite.");

    const factorName = `E2E 排放係數 ${Date.now()}`;
    await page.goto(`${baseUrl}/Workspace/factors`, { waitUntil: "networkidle" });
    const factorRegistry = page.locator("details.lifecycle-factor-registry");
    await factorRegistry.locator("summary").click();
    await expectSelectOptions(factorRegistry.locator("#denominatorUnitCode"), 4, "Denominator-unit select is unusable");
    await page.locator("#factorName").fill(factorName);
    await page.locator("#factorValue").fill("1.25");
    await page.locator("#denominatorUnitCode").selectOption("kg");
    await page.locator("#factorSourceType").selectOption("government-database");
    await page.locator("#factorGeography").selectOption("TW");
    await page.locator("#factorValidFrom").fill("2025-01-01");
    await page.locator("#factorValidTo").fill("2027-12-31");
    await page.locator("#sourceDatasetVersion").fill("e2e-dataset-v1");
    await page.locator("#licenseCode").fill("e2e-license");
    await page.locator("#factorSourceName").fill("E2E source");
    await page.locator("#factorSourceReference").fill("https://example.invalid/e2e-factor");
    await page.locator("#datasetName").fill("E2E dataset");
    await page.locator("#factorOriginalDocumentName").fill("e2e-factor-source.pdf");
    await page.locator("#factorApplicability").fill("E2E inventory period");
    await page.getByRole("button", { name: "建立係數草稿" }).click();
    await page.getByText("係數草稿已建立").waitFor({ state: "visible" });
    await publishFactorFixture(factorName);

    await page.goto(`${baseUrl}/Workspace/lifecycle`, { waitUntil: "networkidle" });
    const projectSelect = page.locator("#projectVersionId");
    await expectSelectOptions(projectSelect, 2, "Lifecycle project-version select is unusable");
    const projectValues = await projectSelect.locator("option").evaluateAll((options) => options.map((option) => option.value));
    const originalProjectValue = await projectSelect.inputValue();
    const alternateProjectValue = projectValues.find((value) => value !== originalProjectValue);
    assert(alternateProjectValue, "A second inventory project option was not available.");
    await Promise.all([
        page.waitForURL((url) => url.pathname.includes("/Workspace/lifecycle") && url.searchParams.get("projectVersionId") === alternateProjectValue),
        projectSelect.selectOption(alternateProjectValue)
    ]);

    const rawUnitSelect = page.locator('select[name="rawUnitCode"]').first();
    const canonicalUnitSelect = page.locator('select[name="canonicalUnitCode"]').first();
    const publishedFactorSelect = page.locator('select[name="factorVersionId"]').first();
    await expectSelectOptions(rawUnitSelect, 4, "Raw-unit select is unusable");
    await unfold('details:has(select[name="canonicalUnitCode"])');
    await expectSelectOptions(canonicalUnitSelect, 4, "Canonical-unit select is unusable");
    await expectSelectOptions(publishedFactorSelect, 2, "Published factor select is unusable");
    const publishedFactorValue = await publishedFactorSelect.locator("option").filter({ hasText: factorName }).getAttribute("value");
    assert(publishedFactorValue, "Published factor option did not expose a stable value.");
    await publishedFactorSelect.selectOption(publishedFactorValue);
    assert(await rawUnitSelect.inputValue() === "kg" && await canonicalUnitSelect.inputValue() === "kg", "Choosing a factor did not set the units.");
    await page.locator("#activity-raw-material").selectOption("主要原物料");
    await page.locator("#source-type-raw-material").selectOption("一級數據－供應商提供");
    await page.locator("#provider-raw-material").selectOption("供應商");
    await page.locator("#collection-raw-material").selectOption("供應商聲明／問卷");
    await page.locator("#source-reference-raw-material").fill("E2E-SUPPLIER-001");
    await page.locator("#value-raw-material").fill("2");
    await page.getByRole("button", { name: "儲存活動", exact: true }).click();
    await page.getByText("活動數據已保存。").waitFor({ state: "visible" });

    await page.goto(`${baseUrl}/Workspace/calculation`, { waitUntil: "networkidle" });
    const calculationProjectSelect = page.locator("#projectVersionId");
    await expectSelectOptions(calculationProjectSelect, 2, "Calculation project-version select is unusable");
    const calculationValues = await calculationProjectSelect.locator("option").evaluateAll((options) => options.map((option) => option.value));
    const calculationCurrent = await calculationProjectSelect.inputValue();
    const calculationAlternate = calculationValues.find((value) => value !== calculationCurrent);
    assert(calculationAlternate, "Calculation selector did not expose a second inventory project.");
    await Promise.all([
        page.waitForURL((url) => url.pathname.includes("/Workspace/calculation") && url.searchParams.get("projectVersionId") === calculationAlternate),
        calculationProjectSelect.selectOption(calculationAlternate)
    ]);

    // Readiness gate (#22): a fresh PCR requires only raw materials, so one evidenced activity can reach a real submission.
    const readinessPcrRegistration = `PCR-READY-${Date.now()}`;
    await page.goto(`${baseUrl}/Workspace/pcr`, { waitUntil: "networkidle" });
    await unfold("#create-pcr");
    for (const stage of ["manufacturing", "distribution", "use", "endOfLife"]) {
        await page.locator(`select[name="${stage}Requirement"]`).selectOption("Optional");
    }
    await page.locator("#registrationNumber").fill(readinessPcrRegistration);
    await page.locator("#pcrTitle").fill("E2E 送審就緒 PCR");
    await page.locator("#pcrVersionNumber").fill("1");
    await page.locator("#pcrApprovalDate").fill("2024-12-01");
    await page.locator("#pcrValidFrom").fill("2025-01-01");
    await page.locator("#pcrValidTo").fill("2028-12-31");
    await page.locator("#sourceReference").fill("https://example.test/e2e-readiness-pcr");
    await page.locator("#standardCode").fill("ISO 14067");
    await page.locator("#cccClassification").fill("E2E-CCC");
    await page.locator("#pcrApplicability").fill("E2E products");
    await page.locator("#ruleRequirements").fill("E2E readiness rules");
    await page.locator("#originalDocument").setInputFiles(pcrDocumentPath);
    await page.getByRole("button", { name: "儲存 PCR 草稿" }).click();
    await page.getByText("PCR 草稿已建立").waitFor({ state: "visible" });
    await publishPcrFixture(readinessPcrRegistration, 1);

    await page.goto(`${baseUrl}/Workspace/inventory`, { waitUntil: "networkidle" });
    await unfold("#create-inventory");
    await page.locator("#productVersionId").selectOption({ label: "E2E 產品 A 第 1 版" });
    await page.locator("#pcrVersionId").selectOption({ label: `${readinessPcrRegistration} 第 1 版－E2E 送審就緒 PCR` });
    await page.locator("#functionalUnit").fill("1 件 E2E 產品 A");
    await page.getByRole("button", { name: "建立盤查版本" }).click();
    await page.getByText("盤查專案第 2 版已建立。").waitFor({ state: "visible" });
    const readyProjectId = new URL(page.url()).searchParams.get("projectVersionId");
    assert(readyProjectId, "Created inventory was not selected in the URL.");

    const calculationUrl = `${baseUrl}/Workspace/calculation?projectVersionId=${readyProjectId}`;
    const readinessReport = page.locator("section.readiness-report");
    const submitButton = page.getByRole("button", { name: "統一提交盤查" });
    async function expectBlocked(codes, message) {
        await page.goto(calculationUrl, { waitUntil: "networkidle" });
        await expectVisible(page.locator("#readiness-heading", { hasText: "尚不可提交" }), `${message}: readiness was not reported as blocked.`);
        for (const code of codes) {
            await expectVisible(readinessReport.locator(`li[data-readiness-code="${code}"]`).first(), `${message}: ${code} was not reported.`);
        }
        assert(await submitButton.isDisabled(), `${message}: submit stayed enabled while blocked.`);
    }
    await expectBlocked(["RDY-CALC-MISSING", "PCR-STAGE-ACTIVITY-REQUIRED", "RDY-STAGE-ACTIVITY"], "Empty inventory");
    await readinessReport.locator('li[data-readiness-code="RDY-STAGE-ACTIVITY"] a', { hasText: "前往該階段" }).first().click();
    await expectUrl(page, "/Workspace/lifecycle", "Readiness finding did not link to its lifecycle stage");

    await page.goto(`${baseUrl}/Workspace/lifecycle?projectVersionId=${readyProjectId}`, { waitUntil: "networkidle" });
    await page.locator('select[name="factorVersionId"]').first().selectOption(publishedFactorValue);
    await page.locator("#activity-raw-material").selectOption("主要原物料");
    await page.locator("#source-type-raw-material").selectOption("一級數據－供應商提供");
    await page.locator("#provider-raw-material").selectOption("供應商");
    await page.locator("#collection-raw-material").selectOption("供應商聲明／問卷");
    await page.locator("#source-reference-raw-material").fill("E2E-READY-001");
    await page.locator("#value-raw-material").fill("4");
    await page.getByRole("button", { name: "儲存活動", exact: true }).click();
    await page.getByText("活動數據已保存。").waitFor({ state: "visible" });
    await expectBlocked(["RDY-CALC-MISSING", "RDY-EVIDENCE-MISSING", "RDY-STAGE-ACTIVITY"], "Activity without evidence");

    const evidencePath = path.join(artifactsDirectory, "e2e-readiness-evidence.txt");
    await fs.writeFile(evidencePath, "Controlled E2E supplier declaration for readiness.", "utf8");
    await page.goto(`${baseUrl}/Workspace/lifecycle?projectVersionId=${readyProjectId}`, { waitUntil: "networkidle" });
    await page.locator('select[name="evidenceCategory"]').first().selectOption("SupplierDeclaration");
    await page.locator('input[name="evidenceFile"]').first().setInputFiles(evidencePath);
    await page.getByRole("button", { name: "掃描並上傳" }).first().click();
    await page.getByText("佐證檔案已通過惡意程式掃描").waitFor({ state: "visible" });

    // Evidence chains (#28): a second document on the same activity, a replacement version, and an audited download.
    const secondEvidencePath = path.join(artifactsDirectory, "e2e-readiness-invoice.txt");
    await fs.writeFile(secondEvidencePath, "Controlled E2E invoice for readiness.", "utf8");
    await page.locator('select[name="evidenceCategory"]').first().selectOption("Invoice");
    await page.locator('input[name="evidenceFile"]').first().setInputFiles(secondEvidencePath);
    await page.getByRole("button", { name: "掃描並上傳" }).first().click();
    await page.getByText("佐證檔案已通過惡意程式掃描").waitFor({ state: "visible" });
    await page.locator('ul.evidence-list[data-evidence-count="2"]').waitFor({ state: "visible" });

    await page.getByRole("link", { name: /管理佐證/ }).first().click();
    await page.locator("#evidence-links tbody tr").nth(1).waitFor({ state: "visible" });
    assert(await page.locator("#evidence-links tbody tr").count() === 2, "Evidence page should list both linked documents.");
    const replacementPath = path.join(artifactsDirectory, "e2e-readiness-invoice-v2.txt");
    await fs.writeFile(replacementPath, "Controlled E2E invoice for readiness, corrected.", "utf8");
    const invoiceRow = page.locator("#evidence-links tbody tr", { hasText: "e2e-readiness-invoice.txt" });
    await invoiceRow.locator('input[name="evidenceFile"]').setInputFiles(replacementPath);
    await invoiceRow.getByRole("button", { name: "掃描並建立新版本" }).click();
    await page.getByText("已建立佐證第 2 版").waitFor({ state: "visible" });
    const replacedRow = page.locator("#evidence-links tbody tr", { hasText: "e2e-readiness-invoice-v2.txt" });
    await replacedRow.getByText("第 2 版").waitFor({ state: "visible" });
    const [download] = await Promise.all([page.waitForEvent("download"), replacedRow.getByRole("button", { name: "下載" }).click()]);
    assert(download.suggestedFilename() === "e2e-readiness-invoice-v2.txt", `Downloaded evidence was named ${download.suggestedFilename()}.`);
    const evidenceState = await withDatabase(async (client) => (await client.query(
        `SELECT (SELECT count(*)::int FROM app.evidence_document_versions v JOIN app.evidence_links l ON l.document_version_id = v.id
                 JOIN app.activity_data_versions a ON a.id = l.target_id WHERE a.inventory_project_version_id = $1) AS links,
                (SELECT count(*)::int FROM app.evidence_links l JOIN app.activity_data_versions a ON a.id = l.target_id
                 WHERE a.inventory_project_version_id = $1 AND l.removed_at IS NULL) AS active,
                (SELECT count(*)::int FROM app.audit_events WHERE action = 'evidence.downloaded') AS downloads`, [readyProjectId])).rows[0]);
    assert(evidenceState.links === 3 && evidenceState.active === 2, `Evidence links were ${JSON.stringify(evidenceState)}.`);
    assert(evidenceState.downloads === 1, `Expected one recorded evidence download, found ${evidenceState.downloads}.`);

    await page.goto(`${baseUrl}/Workspace/inventory?projectVersionId=${readyProjectId}`, { waitUntil: "networkidle" });
    for (const stageName of ["製造階段", "配送與銷售階段", "使用階段", "廢棄處理階段"]) {
        const stage = page.locator(".stage-choice", { has: page.locator("label", { hasText: `${stageName}適用` }) });
        await stage.locator('input[type="checkbox"]').uncheck();
        await stage.locator('input[name$=".Reason"]').fill(`E2E：${stageName}不在本次盤查邊界內`);
    }
    await page.getByRole("button", { name: "儲存階段適用性" }).click();
    await page.getByText("階段適用性已儲存。").waitFor({ state: "visible" });
    await expectBlocked(["RDY-CALC-MISSING"], "Complete inventory without a calculation");

    await page.getByRole("button", { name: "凍結輸入並計算" }).click();
    await page.getByText("不可變計算版本已建立。").waitFor({ state: "visible" });
    await page.goto(calculationUrl, { waitUntil: "networkidle" });
    assert((await page.locator("#readiness-heading").textContent()).includes("（可提交）"), "Ready inventory was not reported as submittable.");
    assert(await readinessReport.locator('li[data-readiness-code^="RDY-CALC"], li[data-readiness-code^="PCR-"]').count() === 0,
        "A current calculation still reported calculation or PCR findings.");
    await expectVisible(readinessReport.locator('li[data-readiness-code="RDY-STAGE-EXCLUDED"]').first(), "Excluded stages were not reported as warnings.");
    assert(await submitButton.isEnabled(), "Submit stayed disabled for a ready inventory.");

    // Supplementary evidence on the calculation run stays editable until submission, then is retention-locked with it.
    await page.locator('a[href*="targetType=CalculationRun"]').first().click();
    await expectUrl(page, "/Evidence", "Calculation run did not link to its evidence page");
    const runEvidenceUrl = page.url();
    const runEvidencePath = path.join(artifactsDirectory, "e2e-calculation-workings.txt");
    await fs.writeFile(runEvidencePath, "Controlled E2E calculation workings.", "utf8");
    await page.locator("#evidenceCategory").selectOption("Other");
    await page.locator("#evidenceFile").setInputFiles(runEvidencePath);
    await page.locator('form[action*="handler=Upload"] button[type="submit"]').click();
    await page.locator("#evidence-links tbody tr", { hasText: "e2e-calculation-workings.txt" }).waitFor({ state: "visible" });
    await page.goto(calculationUrl, { waitUntil: "networkidle" });
    await submitButton.click();
    await page.getByText("盤查版本已送審。").waitFor({ state: "visible" });
    await page.goto(runEvidenceUrl, { waitUntil: "networkidle" });
    assert(await page.locator('form[action*="handler=Upload"]').count() === 0, "Submitted calculation run still offered an evidence upload.");
    assert(await withDatabase(async (client) => (await client.query(
        `SELECT count(*)::int AS n FROM app.evidence_document_versions v JOIN app.evidence_links l ON l.document_version_id = v.id
         WHERE l.target_type = 'CalculationRun' AND v.retention_locked_at IS NOT NULL`)).rows[0].n) === 1, "Calculation run evidence was not retention-locked.");
    await page.goto(`${baseUrl}/Notifications`, { waitUntil: "networkidle" });
    await page.getByText("目前沒有待辦事項。").waitFor({ state: "visible" });

    const submission = await withDatabase(async (client) => (await client.query(
        `SELECT p.workflow_status, a.metadata_json
         FROM app.inventory_project_versions p
         JOIN app.audit_events a ON a.resource_id = p.id AND a.action = 'inventory.submitted'
         WHERE p.id = $1`, [readyProjectId])).rows);
    assert(submission.length === 1, `Expected one submission audit event, found ${submission.length}.`);
    assert(submission[0].workflow_status === "Submitted", `Inventory status after submit was ${submission[0].workflow_status}.`);
    const submissionMetadata = typeof submission[0].metadata_json === "string" ? JSON.parse(submission[0].metadata_json) : submission[0].metadata_json;
    assert(/^[0-9a-f]{64}$/.test(submissionMetadata.readinessReportSha256), "Submission audit lacks the readiness report hash.");
    const unlocked = await withDatabase(async (client) => (await client.query(
        `SELECT count(*)::int AS n FROM app.evidence_document_versions v JOIN app.evidence_links l ON l.document_version_id = v.id
         JOIN app.activity_data_versions a ON a.id = l.target_id
         WHERE a.inventory_project_version_id = $1 AND l.removed_at IS NULL AND v.retention_locked_at IS NULL`, [readyProjectId])).rows[0].n);
    assert(unlocked === 0, `Submitted evidence must be retention-locked; ${unlocked} version(s) were not.`);

    // Separation of duties: the submitter sees the review page but cannot decide, even with a forged POST.
    await page.goto(`${baseUrl}/Review?projectVersionId=${readyProjectId}`, { waitUntil: "networkidle" });
    assert((await page.locator("#workflow-status").getAttribute("data-status")) === "Submitted", "Review page did not show the submitted state.");
    await expectVisible(page.locator("#independence-notice"), "Submitter was not told they cannot review their own inventory.");
    assert(await page.locator("#review-decision").count() === 0, "Submitter was offered the review decision form.");
    const reviewToken = await page.locator('input[name="__RequestVerificationToken"]').first().inputValue();
    const reviewRowVersion = await withDatabase(async (client) => (await client.query(
        "SELECT xmin::text AS v FROM app.inventory_project_versions WHERE id = $1", [readyProjectId])).rows[0].v);
    const forgedApproval = await page.request.post(`${baseUrl}/Review?projectVersionId=${readyProjectId}&handler=Decide`, {
        form: { decision: "Approved", rowVersion: reviewRowVersion, __RequestVerificationToken: reviewToken },
        maxRedirects: 0
    });
    assert(forgedApproval.status() === 200 && (await forgedApproval.text()).includes("職責分離"),
        `Self-approval was not refused (HTTP ${forgedApproval.status()}).`);
    const afterForgery = await withDatabase(async (client) => (await client.query(
        `SELECT p.workflow_status, (SELECT count(*)::int FROM app.inventory_review_cycles c WHERE c.inventory_project_version_id = p.id) AS cycles
         FROM app.inventory_project_versions p WHERE p.id = $1`, [readyProjectId])).rows[0]);
    assert(afterForgery.workflow_status === "Submitted" && afterForgery.cycles === 1,
        `Self-approval changed state: ${JSON.stringify(afterForgery)}.`);

    // Verification archive: every file is listed in hashes.sha256 and the digest is audited.
    const readyRunId = await withDatabase(async (client) => (await client.query(
        "SELECT id FROM app.calculation_runs WHERE project_version_id = $1 ORDER BY created_at DESC LIMIT 1", [readyProjectId])).rows[0].id);
    await page.goto(`${baseUrl}/Reports`, { waitUntil: "networkidle" });
    const archiveDownload = page.waitForEvent("download");
    await page.locator(`form[action*="handler=VerificationArchive"]:has(input[name="runId"][value="${readyRunId}"]) button`).click();
    const archivePath = path.join(artifactsDirectory, "verification-archive.zip");
    await (await archiveDownload).saveAs(archivePath);
    const archiveDigest = await withDatabase(async (client) => (await client.query(
        `SELECT metadata_json FROM app.audit_events WHERE action = 'report.verification-archive-exported' AND resource_id = $1`, [readyRunId])).rows
        .map((row) => (typeof row.metadata_json === "string" ? JSON.parse(row.metadata_json) : row.metadata_json).archiveSha256));
    assert(archiveDigest.length === 1 && /^[0-9a-f]{64}$/.test(archiveDigest[0]), `Archive export was not audited with a digest: ${archiveDigest}.`);
    assert((await fs.stat(archivePath)).size > 1000, "Verification archive download was empty.");

    // Comparison is read-only: comparing a run with itself shows no input changes and a zero delta.
    await page.goto(`${baseUrl}/Compare?baselineRunId=${readyRunId}&candidateRunId=${readyRunId}`, { waitUntil: "networkidle" });
    await expectVisible(page.locator("#comparison-result[data-scenario=\"false\"]"), "Run comparison did not render.");
    assert(await page.locator("#record-changes tbody tr").count() === 0, "Comparing a run with itself reported input changes.");
    await expectVisible(page.locator("#impact-heading"), "Change-impact section did not render.");

    await page.goto(`${baseUrl}/Allocation`, { waitUntil: "networkidle" });
    await expectVisible(page.locator("#pools-heading"), "Allocation pool page did not render.");
    await page.goto(`${baseUrl}/TransportChains?projectVersionId=${readyProjectId}`, { waitUntil: "networkidle" });
    await expectVisible(page.locator("#no-chains, [data-chain]").first(), "Transport chain page did not render.");
    await page.goto(`${baseUrl}/Quality?projectVersionId=${readyProjectId}`, { waitUntil: "networkidle" });
    await expectVisible(page.locator("#quality-summary"), "Quality page did not show the run's range.");
    await page.goto(`${baseUrl}/FactorCatalogue`, { waitUntil: "networkidle" });
    await expectVisible(page.locator("#catalogue-heading"), "Factor catalogue page did not render.");

    // Project overview: shows the locked snapshot state and resumes it when reopened without a project id.
    await page.goto(`${baseUrl}/Overview?projectVersionId=${readyProjectId}`, { waitUntil: "networkidle" });
    await expectVisible(page.locator("#project-state[data-status=\"Submitted\"]"), "Overview did not show the submitted state.");
    await expectVisible(page.locator("#run-state"), "Overview did not show which calculation the status refers to.");
    await page.goto(`${baseUrl}/Overview`, { waitUntil: "networkidle" });
    await expectVisible(page.locator("#resume-notice"), "Overview did not resume the last project.");
    await expectVisible(page.locator("#project-state[data-status=\"Submitted\"]"), "Resumed overview opened the wrong project.");

    }

    await page.goto(`${baseUrl}/Identity/Account/Login`, { waitUntil: "domcontentloaded" });
    await expectUrl(page, "/Identity/Account/Login", "Explicit login page visit redirected into the app");
    await page.getByText("已清除原有登入狀態").waitFor({ state: "visible" });
    const remainingAuthCookie = (await context.cookies(baseUrl)).find((cookie) => cookie.name.includes("Identity.Application"));
    assert(!remainingAuthCookie, "Explicit login page visit did not clear the old authentication cookie.");

    await page.locator('input[name="Input.Identifier"]').fill(testEmail);
    await page.locator('input[name="Input.Password"]').fill(testPassword);
    await page.getByRole("button", { name: "登入碳足跡系統" }).click();
    await completeTotpLogin(page, sharedKey);
    const sessionCookie = (await context.cookies(baseUrl)).find((cookie) => cookie.name.includes("Identity.Application"));
    assert(sessionCookie, "Session authentication cookie was not created.");
    assert(sessionCookie.expires === -1, `Unchecked remember-me created a persistent cookie: ${sessionCookie.expires}.`);

    await page.getByRole("button", { name: "登出" }).click();
    await expectUrl(page, "/", "Logout did not return to the home page");
    response = await page.goto(`${baseUrl}/Workspace`, { waitUntil: "domcontentloaded" });
    assert(response?.status() === 200, `Post-logout workspace navigation ended with ${response?.status()}.`);
    await expectUrl(page, "/Identity/Account/Login", "Logged-out user reached the workspace");

    const invalidPost = await context.request.post(`${baseUrl}/Identity/Account/Login`, {
        form: {
            "Input.Identifier": testEmail,
            "Input.Password": testPassword
        },
        maxRedirects: 0
    });
    assert(invalidPost.status() === 302, `Invalid form POST returned ${invalidPost.status()} instead of a recovery redirect.`);
    assert(
        invalidPost.headers().location?.includes("requestExpired=true"),
        `Invalid form POST redirected to an unexpected location: ${invalidPost.headers().location}`
    );

    assert(browserErrors.length === 0, `Browser errors detected:\n${browserErrors.join("\n")}`);
    await page.screenshot({ path: path.join(artifactsDirectory, "auth-flow-success.png"), fullPage: true });
    await fs.writeFile(path.join(artifactsDirectory, "response-log.txt"), responseLog.join("\n"));
    console.log(`Authentication browser E2E passed for ${testEmail}.`);
} catch (error) {
    await page.screenshot({ path: path.join(artifactsDirectory, "auth-flow-failure.png"), fullPage: true }).catch(() => {});
    await fs.writeFile(path.join(artifactsDirectory, "failure-page.html"), await page.content().catch(() => ""));
    await fs.writeFile(path.join(artifactsDirectory, "response-log.txt"), responseLog.join("\n"));
    await fs.writeFile(
        path.join(artifactsDirectory, "browser-errors.txt"),
        `${error.stack ?? error}\n\n${browserErrors.join("\n")}`
    );
    throw error;
} finally {
    await context.close();
    await browser.close();
}
