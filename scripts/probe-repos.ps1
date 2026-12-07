$ErrorActionPreference = 'Continue'

$repos = @(
    'topjohnwu/Magisk',
    'Dr-TSNG/ZygiskNext',
    'LSPosed/LSPosed',
    '5ec1cff/TrickyStore',
    'chiteroman/PlayIntegrityFix',
    'osm0sis/AnyKernel3',
    'Genymobile/scrcpy',
    'Droid-ify/client',
    'RikkaApps/Shizuku',
    'tiann/KernelSU',
    'Baka-SU/BakaSU',
    'simonpunk/susfs4ksu',
    'Sakion-Team/Re-Kernel',
    'vc-teahouse/Baseband-guard',
    'WildKernels/GKI_KernelSU_SUSFS',
    'ravindu644/Droidspaces-OSS',
    'Numbersf/Action-Build',
    'sunshine0523/MiuiX',
    'RepoHooks/OPLUS-KernelSU-SUSFS',
    'KOWX712/KernelSU-SUSFS',
    'KernelSU-Next/KernelSU-Next',
    'SukiSU-Ultra/SukiSU-Ultra',
    'YuKongA/Updater',
    'nekomanga/neko',
    'Z-Labs-Team/zram',
    'KagurazakaNyaa/op13-kernel',
    'OnePlusOSS/kernel_manifest'
)

$headers = @{
    'User-Agent' = 'Lvdao-ToolBox'
    'Accept' = 'application/vnd.github+json'
}

$rows = foreach ($repo in $repos) {
    try {
        $r = Invoke-RestMethod -Uri "https://api.github.com/repos/$repo" -Headers $headers -TimeoutSec 20
        [pscustomobject]@{
            Repo = $repo
            Stars = $r.stargazers_count
            Updated = $r.pushed_at
            License = $r.license.spdx_id
            Archived = $r.archived
            Description = ($r.description -replace '\s+', ' ')
        }
    }
    catch {
        $html = $null
        try {
            $html = Invoke-WebRequest -Uri "https://github.com/$repo" -UseBasicParsing -TimeoutSec 20
        } catch {}

        if ($html -and $html.StatusCode -eq 200) {
            $text = $html.Content
            $desc = [regex]::Match($text, '<meta name="description" content="([^"]*)"').Groups[1].Value
            $updated = [regex]::Match($text, 'datetime="([^"]+)"').Groups[1].Value
            $license = [regex]::Match($text, '>([^<]*(?:GPL|Apache|MIT|BSD|AGPL)[^<]*)</a>').Groups[1].Value
            [pscustomobject]@{
                Repo = $repo
                Stars = 'HTML'
                Updated = $updated
                License = $license.Trim()
                Archived = ''
                Description = $desc
            }
        } else {
            [pscustomobject]@{
                Repo = $repo
                Stars = 'ERR'
                Updated = ''
                License = ''
                Archived = ''
                Description = $_.Exception.Message
            }
        }
    }
}

$rows | Format-Table -AutoSize -Wrap
