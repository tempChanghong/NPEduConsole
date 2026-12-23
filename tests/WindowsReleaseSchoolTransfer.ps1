# Runs in the extracted, verified EXE process of WindowsReleaseOobe.ps1.
. (Join-Path $PSScriptRoot 'WindowsReleaseFileDialog.ps1')
Invoke-Control 'OpenSchoolAuditButton'
$null = Wait-For 'the migration entry in system and audit' { Get-Control 'OpenSchoolTransferButton' -Onscreen -Enabled }
Invoke-Control 'OpenSchoolTransferButton'
$null = Wait-For 'the source confirms the owner can export' { Get-Control 'TransferExportPrimary' -Onscreen -Enabled }
Wait-Text 'TransferExportScope' $fixture.login.code
Size-ReleaseWindow 1160 780
Save-ReleaseScreenshot 'release-source-transfer-ready' 'TransferExportPrimary'
Set-Field 'TransferExportPin' $fixture.login.pin -Secret
Set-Field 'TransferExportPassword' $fixture.transfer.passphrase -Secret
Invoke-Control 'TransferExportPrimary'
Complete-ReleaseFileDialog $fixture.transfer.file '保存学校迁移包' -Save
try { Wait-Text 'TransferExportNotice' '已保存' }
catch {
    $notice = Get-Control 'TransferExportNotice'
    Save-ReleaseScreenshot 'release-source-transfer-unexpected' 'TransferExportClose'
    throw "The release export did not confirm saving. Window status: $($notice.Current.Name)"
}
if (!(Test-Path -LiteralPath $fixture.transfer.file -PathType Leaf)) { throw 'The Windows release did not save the transfer file.' }
Save-ReleaseScreenshot 'release-source-transfer-saved' 'TransferExportClose'
Invoke-Control 'TransferExportClose'
$null = Wait-For 'return to the same audit page' { Get-Control 'OpenSchoolTransferButton' -Onscreen -Enabled }
Write-Output 'PASS: Windows release saved an encrypted package from the main window via the system file picker.'
