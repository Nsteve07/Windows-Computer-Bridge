param(
    [string]$OutputPath = "$env:TEMP\wcb_e3_popup_fixture_result.txt",
    [string]$Title = "WCB Popup Fixture - Permiso",
    [string]$Message = "Este popup bloquea el flujo de prueba controlada. Presione Entendido para continuar.",
    [string]$ButtonText = "Entendido"
)

Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing

[System.Windows.Forms.Application]::EnableVisualStyles()

$form = New-Object System.Windows.Forms.Form
$form.Text = $Title
$form.StartPosition = "CenterScreen"
$form.TopMost = $true
$form.Width = 520
$form.Height = 260
$form.FormBorderStyle = [System.Windows.Forms.FormBorderStyle]::FixedDialog
$form.MaximizeBox = $false
$form.MinimizeBox = $false

$label = New-Object System.Windows.Forms.Label
$label.Text = $Message
$label.AutoSize = $false
$label.Left = 28
$label.Top = 34
$label.Width = 450
$label.Height = 78
$label.Font = New-Object System.Drawing.Font("Segoe UI", 11)

$button = New-Object System.Windows.Forms.Button
$button.Text = $ButtonText
$button.Name = "UnderstandButton"
$button.Left = 340
$button.Top = 145
$button.Width = 130
$button.Height = 42
$button.Font = New-Object System.Drawing.Font("Segoe UI", 10)
$button.Add_Click({
    $dir = [System.IO.Path]::GetDirectoryName($OutputPath)
    if (-not [string]::IsNullOrWhiteSpace($dir)) {
        [System.IO.Directory]::CreateDirectory($dir) | Out-Null
    }
    [System.IO.File]::WriteAllText($OutputPath, "clicked $ButtonText at $(Get-Date -Format o)")
    $form.Close()
})

$form.Controls.Add($label)
$form.Controls.Add($button)
$form.Add_Shown({
    $form.Activate()
    $button.Focus()
})

[System.Windows.Forms.Application]::Run($form)
