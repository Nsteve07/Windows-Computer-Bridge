param(
    [Parameter(Mandatory = $true)][string]$OutputPath,
    [string]$Title = "WCB OCR Visual Popup Fixture",
    [string]$Message = "Este popup visual bloquea el flujo. OCR debe leerlo sin UIA.",
    [string]$ButtonText = "Entendido",
    [int]$Width = 520,
    [int]$Height = 260
)

Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing

$form = New-Object System.Windows.Forms.Form
$form.Text = $Title
$form.Width = $Width
$form.Height = $Height
$form.StartPosition = "CenterScreen"
$form.TopMost = $true
$form.FormBorderStyle = [System.Windows.Forms.FormBorderStyle]::None
$form.BackColor = [System.Drawing.Color]::FromArgb(248, 248, 248)
$form.KeyPreview = $true

$buttonRect = New-Object System.Drawing.Rectangle(($Width - 180), ($Height - 72), 130, 42)
$closeRect = New-Object System.Drawing.Rectangle(($Width - 44), 14, 24, 24)

$form.Add_Paint({
    param($sender, $e)
    $g = $e.Graphics
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $borderPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(210, 210, 210), 2)
    $g.DrawRectangle($borderPen, 1, 1, $sender.Width - 3, $sender.Height - 3)

    $titleFont = New-Object System.Drawing.Font("Segoe UI", 18, [System.Drawing.FontStyle]::Bold)
    $bodyFont = New-Object System.Drawing.Font("Segoe UI", 13, [System.Drawing.FontStyle]::Regular)
    $buttonFont = New-Object System.Drawing.Font("Segoe UI", 12, [System.Drawing.FontStyle]::Bold)
    $darkBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(32, 32, 32))
    $mutedBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(72, 72, 72))
    $buttonBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(232, 242, 255))
    $buttonBorderPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(0, 102, 204), 2)

    $g.DrawString("Popup visual OCR", $titleFont, $darkBrush, 34, 34)
    $g.DrawString($Message, $bodyFont, $mutedBrush, 36, 94)
    $g.FillRectangle($buttonBrush, $buttonRect)
    $g.DrawRectangle($buttonBorderPen, $buttonRect)
    $buttonSize = $g.MeasureString($ButtonText, $buttonFont)
    $g.DrawString($ButtonText, $buttonFont, $darkBrush, $buttonRect.Left + (($buttonRect.Width - $buttonSize.Width) / 2), $buttonRect.Top + (($buttonRect.Height - $buttonSize.Height) / 2))
    $g.DrawString("X", $buttonFont, $mutedBrush, $closeRect.Left + 5, $closeRect.Top + 1)
})

$form.Add_MouseDown({
    param($sender, $e)
    if ($buttonRect.Contains($e.Location)) {
        New-Item -ItemType Directory -Force -Path ([System.IO.Path]::GetDirectoryName($OutputPath)) | Out-Null
        "clicked $ButtonText at $(Get-Date -Format o)" | Set-Content -LiteralPath $OutputPath -Encoding UTF8
        $sender.Close()
    }
    elseif ($closeRect.Contains($e.Location)) {
        New-Item -ItemType Directory -Force -Path ([System.IO.Path]::GetDirectoryName($OutputPath)) | Out-Null
        "clicked close at $(Get-Date -Format o)" | Set-Content -LiteralPath $OutputPath -Encoding UTF8
        $sender.Close()
    }
})

$form.Add_KeyDown({
    param($sender, $e)
    if ($e.KeyCode -eq [System.Windows.Forms.Keys]::Escape) {
        $sender.Close()
    }
})

$form.Add_Shown({
    param($sender, $e)
    $sender.TopMost = $true
    $sender.BringToFront()
    $sender.Activate()
})

[void]$form.ShowDialog()
