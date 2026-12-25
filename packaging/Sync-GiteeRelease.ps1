param(
    [Parameter(Mandatory = $true)][ValidatePattern('^v\d+\.\d+\.\d+$')][string]$Tag,
    [Parameter(Mandatory = $true)][string]$AssetDirectory,
    [string]$ReleaseNotes = ""
)

$ErrorActionPreference = 'Stop'
$owner = 'cieadmin'
$repository = 'CIE'
$token = $env:GITEE_TOKEN
if ([string]::IsNullOrWhiteSpace($token)) { throw 'Gitee credentials are missing.' }

# Only mirror update packages. Old releases may not include Mac or Linux.
$packages = @('CIE-Update.zip')
foreach ($name in 'CIE-Linux-x64.tar.gz', 'CIE-macOS-arm64.zip', 'CIE-macOS-x64.zip') {
    if ((Test-Path -LiteralPath (Join-Path $AssetDirectory $name)) -or
        (Test-Path -LiteralPath (Join-Path $AssetDirectory "$name.sha256"))) {
        $packages += $name
    }
}
$assets = foreach ($name in $packages) {
    $package = Get-Item -LiteralPath (Join-Path $AssetDirectory $name)
    $checksum = Get-Item -LiteralPath "$($package.FullName).sha256"
    $expected = ((Get-Content -LiteralPath $checksum.FullName -Raw).Trim() -split '\s+')[0]
    if ((Get-FileHash -LiteralPath $package.FullName -Algorithm SHA256).Hash -ne $expected) {
        throw "GitHub release checksum mismatch: $name"
    }
    $checksum
    $package
}

$tagRef = "refs/tags/$Tag"
if ((git rev-parse --is-shallow-repository) -eq 'true') {
    git fetch --unshallow --tags origin
    if ($LASTEXITCODE -ne 0) { throw 'Could not fetch full release history.' }
}
$commit = git rev-parse --verify "$tagRef^{commit}"
if ($LASTEXITCODE -ne 0) { throw "GitHub tag $Tag was not found." }
$gitUrl = "https://gitee.com/$owner/$repository.git"
$env:GIT_TERMINAL_PROMPT = '0'
$authorization = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes("oauth2:$token"))
$gitOptions = @('-c', 'credential.helper=', '-c', 'credential.interactive=never', '-c', "http.extraheader=Authorization: Basic $authorization")

# Allow only fast-forward updates. An old Gitee-created tag must not block package repair.
git @gitOptions push $gitUrl "${commit}:refs/heads/main"
if ($LASTEXITCODE -ne 0) { Write-Warning 'Gitee main could not be fast-forwarded.' }
$remoteRefs = @(git @gitOptions ls-remote $gitUrl $tagRef "$tagRef^{}")
if ($LASTEXITCODE -ne 0) { throw 'Could not check Gitee tags.' }
if ($remoteRefs.Count -eq 0) {
    git @gitOptions push $gitUrl "${tagRef}:$tagRef"
    if ($LASTEXITCODE -ne 0) { throw "Could not mirror $Tag. Stopped before creating a release pointing at a different commit." }
} elseif (($remoteRefs -split '\s+') -notcontains $commit) {
    Write-Warning "Existing Gitee tag $Tag differs from GitHub ($commit). Preserving the published tag and repairing attachments."
}

$api = "https://gitee.com/api/v5/repos/$owner/$repository"
$encodedToken = [Uri]::EscapeDataString($token)
$release = $null
$page = 1
do {
    Write-Host "Looking for Gitee release $Tag (page $page)..."
    $releasePage = Invoke-RestMethod -Method Get -Uri "$api/releases?access_token=$encodedToken&page=$page&per_page=100" -TimeoutSec 90
    $release = $releasePage | Where-Object { $_.tag_name -eq $Tag } | Select-Object -First 1
    if ($null -ne $release -or $releasePage.Count -lt 100) { break }
    $page++
} while ($true)

if ($null -eq $release) {
    if ([string]::IsNullOrWhiteSpace($ReleaseNotes)) {
        $ReleaseNotes = "CIE Launcher $Tag - update packages."
    }
    $createBody = @{
        access_token = $token
        tag_name = $Tag
        name = $Tag
        body = $ReleaseNotes
        target_commitish = 'main'
        prerelease = 'false'
    }
    Write-Host "Creating Gitee release $Tag..."
    $release = Invoke-RestMethod -Method Post -Uri "$api/releases" -ContentType 'application/x-www-form-urlencoded' -Body $createBody -TimeoutSec 90
}
$releaseId = $release.id
if (-not $releaseId) { throw "Gitee did not return a release ID for $Tag." }

$uploadUri = "$api/releases/$releaseId/attach_files"
function Get-ReleaseAttachments {
    $result = Invoke-RestMethod -Method Get -Uri "${uploadUri}?access_token=$encodedToken" -TimeoutSec 45 -MaximumRetryCount 2 -RetryIntervalSec 3
    return $result
}

function Test-RemoteFile([IO.FileInfo]$File, [array]$Attachments) {
    $existing = $Attachments | Where-Object { $_.name -ceq $File.Name } | Select-Object -First 1
    if ($null -eq $existing) { return $false }
    if ($existing.size -ne $File.Length) {
        throw "Gitee has a different size for $($File.Name). Check the existing attachment before replacing it."
    }
    return $true
}

$curl = if ($IsWindows) { 'curl.exe' } else { 'curl' }
$nullDevice = if ($IsWindows) { 'NUL' } else { '/dev/null' }
$attachments = @(Get-ReleaseAttachments)
$failed = @()
foreach ($asset in $assets) {
    $name = $asset.Name
    try {
        if (Test-RemoteFile $asset $attachments) {
            Write-Host "Already present on Gitee: $name"
            continue
        }
        for ($attempt = 1; $attempt -le 2; $attempt++) {
            if ($attempt -gt 1) {
                Start-Sleep -Seconds 8
                $attachments = @(Get-ReleaseAttachments)
                if (Test-RemoteFile $asset $attachments) { break }
            }
            Write-Host "Uploading $name to Gitee (attempt $attempt/2)"
            $status = & $curl --http1.1 --fail --silent --show-error --connect-timeout 20 --max-time 210 `
                --speed-limit 1024 --speed-time 45 --header 'Expect:' --output $nullDevice `
                --write-out 'HTTP %{http_code}, sent %{size_upload} bytes' `
                --form-string "access_token=$token" --form "file=@$($asset.FullName)" $uploadUri
            $code = $LASTEXITCODE
            Write-Host "$name - $status (curl $code)"
            # The server can finish the upload even when its response times out.
            $attachments = @(Get-ReleaseAttachments)
            if (Test-RemoteFile $asset $attachments) { break }
        }
        if (-not (Test-RemoteFile $asset $attachments)) { throw 'No matching remote attachment after two attempts.' }
        Write-Host "Confirmed on Gitee: $name"
    } catch {
        Write-Warning "Could not mirror $name. $($_.Exception.Message)"
        $failed += $name
    }
}
if ($failed.Count) { throw "Gitee missing or mismatched attachments: $($failed -join ', '). Run the Gitee sync workflow for $Tag to retry." }
Write-Host "Gitee release ready: https://gitee.com/$owner/$repository/releases/tag/$Tag"
exit 0
