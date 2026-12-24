import json
import sys


def fail(message):
    raise SystemExit(message)


def published_ports(service):
    return service.get("ports", [])


def require_loopback(compose, profile):
    for service_name, service in compose.get("services", {}).items():
        for port in published_ports(service):
            if port.get("host_ip") not in {"127.0.0.1", "::1"}:
                fail(f"{profile}: {service_name} port {port.get('published')} is not loopback-bound")


with open(sys.argv[1], encoding="utf-8") as source:
    development = json.load(source)
with open(sys.argv[2], encoding="utf-8") as source:
    production = json.load(source)

require_loopback(development, "development")
require_loopback(production, "production")

storage = development.get("services", {}).get("object-storage", {})
# 4.48 (latest numbered release) carries fixable High Go CVEs; this exact scanned snapshot digest replaces it.
if storage.get("image", "") != "chrislusf/seaweedfs:dev@sha256:5d9b480e4b52d33d59f813fecbbf4a83e59ff99c7285ce23d3eb3c2f9db31b20":
    fail("development: object storage must use the pinned supported image")
if {str(port.get("target")) for port in published_ports(storage)} != {"9000"}:
    fail("development: only the S3 API may be published, not storage administration services")
if not storage.get("environment", {}).get("AWS_SECRET_ACCESS_KEY"):
    fail("development: object storage authentication is required")
if any(volume.get("source", "").endswith("minio-data") for volume in storage.get("volumes", [])):
    fail("development: legacy MinIO data must never be mounted by the replacement service")

production_services = production.get("services", {})
unexpected = set(production_services) - {"migrate", "factor-sync", "web"}
if unexpected:
    fail(f"production: infrastructure services must not be published: {sorted(unexpected)}")

for service_name in ("migrate", "factor-sync", "web"):
    service = production_services.get(service_name, {})
    environment = service.get("environment", {})
    if environment.get("ASPNETCORE_ENVIRONMENT") != "Production":
        fail(f"production: {service_name} must use Production")
    if environment.get("DEPLOYMENT__HARDENED") != "true":
        fail(f"production: {service_name} does not enable hardened deployment validation")
    if environment.get("SECURITY__REQUIREHTTPSCOOKIES") != "true":
        fail(f"production: {service_name} does not require secure cookies")
    if environment.get("ASPNETCORE_HTTPS_PORT") != "443":
        fail(f"production: {service_name} does not define the public HTTPS port")
    if environment.get("DATAPROTECTION__KEYPATH") != "/keys":
        fail(f"production: {service_name} does not define persistent Data Protection keys")
    if service.get("cap_drop") != ["ALL"] or service.get("security_opt") != ["no-new-privileges:true"] \
            or service.get("read_only") is not True or not service.get("mem_limit") or not service.get("pids_limit"):
        fail(f"production: {service_name} must run read-only, without privileges and with resource limits")
    if not any(volume.get("type") == "volume" and volume.get("target") == "/keys"
               for volume in service.get("volumes", [])):
        fail(f"production: {service_name} does not mount the Data Protection volume")

if published_ports(production_services.get("migrate", {})):
    fail("production: migrate must not publish ports")
for profile, compose in (("development", development), ("production", production)):
    services = compose["services"]
    if "factor-sync" in services["web"].get("depends_on", {}):
        fail(f"{profile}: factor synchronization must not block web startup")
    if services["factor-sync"].get("command") != ["--sync-factors", "--deployment"]:
        fail(f"{profile}: factor synchronization must use its independent deployment command")
    if published_ports(services["factor-sync"]):
        fail(f"{profile}: factor synchronization must not publish ports")
