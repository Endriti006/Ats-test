$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing

function Test-LicenseKeyFormat([string] $Key) {
    if ($Key.Length -ne 23) {
        return $false
    }
    for ($i = 0; $i -lt $Key.Length; $i++) {
        if ($i -eq 5 -or $i -eq 11 -or $i -eq 17) {
            if ($Key[$i] -ne '-') {
                return $false
            }
        } elseif (-not (($Key[$i] -ge 'A' -and $Key[$i] -le 'Z') -or
                         ($Key[$i] -ge '0' -and $Key[$i] -le '9'))) {
            return $false
        }
    }
    return $true
}

$form = New-Object Windows.Forms.Form
$form.Text = 'HooligansBot License Activator'
$form.Size = New-Object Drawing.Size(470, 190)
$form.StartPosition = 'CenterScreen'
$form.FormBorderStyle = 'FixedDialog'
$form.MaximizeBox = $false
$form.MinimizeBox = $false

$label = New-Object Windows.Forms.Label
$label.Text = 'Enter the license key to use on this computer:'
$label.Location = New-Object Drawing.Point(18, 18)
$label.AutoSize = $true
$form.Controls.Add($label)

$keyInput = New-Object Windows.Forms.TextBox
$keyInput.Location = New-Object Drawing.Point(20, 48)
$keyInput.Size = New-Object Drawing.Size(412, 25)
$keyInput.MaxLength = 23
$form.Controls.Add($keyInput)

$save = New-Object Windows.Forms.Button
$save.Text = 'Save key'
$save.Location = New-Object Drawing.Point(246, 92)
$save.Size = New-Object Drawing.Size(90, 30)
$form.Controls.Add($save)

$cancel = New-Object Windows.Forms.Button
$cancel.Text = 'Cancel'
$cancel.Location = New-Object Drawing.Point(342, 92)
$cancel.Size = New-Object Drawing.Size(90, 30)
$cancel.DialogResult = [Windows.Forms.DialogResult]::Cancel
$form.Controls.Add($cancel)
$form.CancelButton = $cancel

$save.Add_Click({
    $key = $keyInput.Text.Trim().ToUpperInvariant()
    if (-not (Test-LicenseKeyFormat $key)) {
        [Windows.Forms.MessageBox]::Show(
            'Use the format XXXXX-XXXXX-XXXXX-XXXXX with uppercase letters and digits.',
            'Invalid license key',
            [Windows.Forms.MessageBoxButtons]::OK,
            [Windows.Forms.MessageBoxIcon]::Warning) | Out-Null
        return
    }

    $configDirectory = Join-Path $PSScriptRoot 'BepInEx\config'
    $keyPath = Join-Path $configDirectory 'hooligansbot.key'
    $cachePath = Join-Path $configDirectory 'hooligansbot.cache'
    try {
        [IO.Directory]::CreateDirectory($configDirectory) | Out-Null
        $previousKey = ''
        if (Test-Path -LiteralPath $keyPath) {
            $previousKey = [IO.File]::ReadAllText($keyPath).Trim().ToUpperInvariant()
        }
        [IO.File]::WriteAllText(
            $keyPath,
            $key + [Environment]::NewLine,
            [System.Text.UTF8Encoding]::new($false))
        if ($previousKey -ne $key -and (Test-Path -LiteralPath $cachePath)) {
            Remove-Item -LiteralPath $cachePath -Force
        }
        [Windows.Forms.MessageBox]::Show(
            'The key was saved. Close Hooligans if it is running, then launch the game again to verify the license.',
            'License key saved',
            [Windows.Forms.MessageBoxButtons]::OK,
            [Windows.Forms.MessageBoxIcon]::Information) | Out-Null
        $form.Close()
    } catch [UnauthorizedAccessException] {
        $choice = [Windows.Forms.MessageBox]::Show(
            'Windows requires administrator permission to update this game folder. Relaunch the activator with permission?',
            'Administrator permission required',
            [Windows.Forms.MessageBoxButtons]::YesNo,
            [Windows.Forms.MessageBoxIcon]::Question)
        if ($choice -eq [Windows.Forms.DialogResult]::Yes) {
            $arguments = '-NoProfile -ExecutionPolicy Bypass -File "' + $PSCommandPath + '"'
            Start-Process -FilePath 'powershell.exe' -ArgumentList $arguments -Verb RunAs
            $form.Close()
        }
    } catch {
        [Windows.Forms.MessageBox]::Show(
            'The key could not be saved. Verify that the game folder is writable.',
            'Unable to save license key',
            [Windows.Forms.MessageBoxButtons]::OK,
            [Windows.Forms.MessageBoxIcon]::Error) | Out-Null
    }
})

[void] $form.ShowDialog()
