[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$container = 'baqu-sql-test-' + [Guid]::NewGuid().ToString('N')
$image = 'mcr.microsoft.com/mssql/server:2022-CU20-ubuntu-22.04'
$oldPassword = $env:MSSQL_SA_PASSWORD
$oldSqlcmdPassword = $env:SQLCMDPASSWORD
$oldConnection = $env:BAQU_TEST_SQL_CONNECTION_STRING
$attempted = $false
try {
    & docker image inspect $image --format '{{.Id}}' | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Required SQL image is not cached; no automatic pull performed.' }
    $env:MSSQL_SA_PASSWORD = 'Baqu!' + [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
    $attempted = $true
    & docker run --pull never --detach --name $container --memory 3g --cpus 2 `
        --publish '127.0.0.1::1433' --env ACCEPT_EULA=Y --env MSSQL_PID=Developer `
        --env MSSQL_MEMORY_LIMIT_MB=2048 --env MSSQL_SA_PASSWORD $image | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Could not start disposable SQL container.' }
    $env:SQLCMDPASSWORD = $env:MSSQL_SA_PASSWORD
    $ready = $false
    for ($i = 0; $i -lt 90; $i++) {
        $running = & docker inspect $container --format '{{.State.Running}}'
        if ($running -ne 'true') { throw 'Owned SQL container exited during startup; inspect its resource limits.' }
        & docker exec --env SQLCMDPASSWORD $container /opt/mssql-tools18/bin/sqlcmd `
            -S localhost -U sa -C -b -l 2 -Q 'SET NOCOUNT ON; SELECT 1' 2>&1 | Out-Null
        if ($LASTEXITCODE -eq 0) { $ready = $true; break }
        Start-Sleep -Seconds 2
    }
    if (!$ready) { throw 'Disposable SQL did not become ready in 180 seconds.' }
    $binding = (& docker port $container 1433/tcp).Trim()
    if ($LASTEXITCODE -ne 0 -or $binding -notmatch '^127\.0\.0\.1:(\d+)$') {
        throw 'Expected a loopback-only random SQL port.'
    }
    $port = $Matches[1]
    $env:BAQU_TEST_SQL_CONNECTION_STRING = "Server=127.0.0.1,$port;Database=master;User ID=sa;Password=$env:MSSQL_SA_PASSWORD;Encrypt=false;Connect Retry Count=0;Pooling=false;Connect Timeout=5"
    Write-Host "Running isolated SQL tests in owned container $container (loopback only)."
    & dotnet test (Join-Path $PSScriptRoot 'BAQU.Tests.csproj') -c Release --no-restore `
        --filter 'Category=SqlIntegration' --verbosity minimal
    if ($LASTEXITCODE -ne 0) { throw 'SQL integration tests failed.' }
}
finally {
    $env:MSSQL_SA_PASSWORD = $oldPassword
    $env:SQLCMDPASSWORD = $oldSqlcmdPassword
    $env:BAQU_TEST_SQL_CONNECTION_STRING = $oldConnection
    if ($attempted) {
        $existing = & docker container ls --all --filter "name=$container" --format '{{.Names}}'
        if ($LASTEXITCODE -ne 0) { Write-Error "Could not verify cleanup of owned container $container" }
        if ($existing -eq $container) {
            & docker rm --force $container | Out-Null
            if ($LASTEXITCODE -ne 0) { Write-Error "Could not remove owned container $container" }
        }
    }
}
