param(
    [string]$TargetDatabase = "carbon_footprint_restore_empty",
    [string]$Container = "carbon-footprint-postgres-1",
    [string]$DatabaseUser = "carbon_app",
    [string]$DatabasePassword = "change-this-local-password"
)

$ErrorActionPreference = "Stop"
if ($TargetDatabase -notmatch '^carbon_footprint_restore_[a-z0-9_]+$') {
    throw "TargetDatabase must start with carbon_footprint_restore_."
}
$dotnet = if (Test-Path ".dotnet/dotnet.exe") { ".dotnet/dotnet.exe" } else { "dotnet" }

docker exec $Container dropdb --username=$DatabaseUser --if-exists $TargetDatabase
if ($LASTEXITCODE -ne 0) { throw "Unable to reset empty rehearsal database." }
docker exec $Container createdb --username=$DatabaseUser $TargetDatabase
if ($LASTEXITCODE -ne 0) { throw "Unable to create empty rehearsal database." }

$published = docker port $Container 5432/tcp | Select-Object -First 1
if ($LASTEXITCODE -ne 0 -or -not $published) { throw "Container $Container does not publish PostgreSQL port 5432." }
$databasePort = ($published -split ':')[-1]

$connectionString = "Host=127.0.0.1;Port=$databasePort;Database=$TargetDatabase;Username=$DatabaseUser;Password=$DatabasePassword;SSL Mode=Disable;GSS Encryption Mode=Disable"
$env:CARBON_DB_CONNECTION = $connectionString
$env:ConnectionStrings__Database = $connectionString
& $dotnet ef database update --project src/CarbonFootprint.Infrastructure --startup-project src/CarbonFootprint.Web --configuration Release --no-build
if ($LASTEXITCODE -ne 0) { throw "Empty database migration rehearsal failed." }

$tableCount = docker exec $Container psql --username=$DatabaseUser --dbname=$TargetDatabase --tuples-only --no-align --command="SELECT count(*) FROM information_schema.tables WHERE table_schema IN ('app','identity','staging');"
if ($LASTEXITCODE -ne 0 -or [int]$tableCount -lt 1) {
    throw "Empty database validation failed."
}
$bootstrapClaimCount = docker exec $Container psql --username=$DatabaseUser --dbname=$TargetDatabase --tuples-only --no-align --command="SELECT count(*) FROM identity.administrator_bootstrap;"
if ($LASTEXITCODE -ne 0 -or [int]$bootstrapClaimCount -ne 0) {
    throw "Fresh database Administrator bootstrap must remain unclaimed."
}
Write-Output "EMPTY_DATABASE_REHEARSAL=PASS"
Write-Output "MIGRATED_TABLES=$tableCount"
Write-Output "ADMINISTRATOR_BOOTSTRAP_CLAIMS=$bootstrapClaimCount"
