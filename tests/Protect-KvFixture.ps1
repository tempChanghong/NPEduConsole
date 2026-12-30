# Only for the empty directory just created by live-kv.mjs, before writing any fixture data.
param([Parameter(Mandatory)][string] $Directory)

$ErrorActionPreference = 'Stop'
$dir = Get-Item -LiteralPath $Directory -Force
$temp = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath())
if (!$dir.PSIsContainer -or $dir.Parent.FullName -ne $temp -or $dir.Name -cnotmatch '^npeduconsole-kv-[a-zA-Z0-9]{6}$' -or
    ($dir.Attributes -band [IO.FileAttributes]::ReparsePoint) -or (Get-ChildItem -LiteralPath $dir.FullName -Force)) {
    throw 'Expected a new empty Console fixture in the current temporary directory.'
}

$principals = @([Security.Principal.WindowsIdentity]::GetCurrent().User.Value, 'S-1-5-18') | Sort-Object -Unique
$acl = [Security.AccessControl.DirectorySecurity]::new()
$acl.SetAccessRuleProtection($true, $false)
foreach ($id in $principals) {
    $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
        [Security.Principal.SecurityIdentifier]::new($id), 'FullControl', 'ContainerInherit,ObjectInherit', 'None', 'Allow'))
}
Set-Acl -LiteralPath $dir.FullName -AclObject $acl
$actual = Get-Acl -LiteralPath $dir.FullName
$rules = $actual.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier])
if (!$actual.AreAccessRulesProtected -or $rules.Count -ne @($principals).Count -or
    (Compare-Object @($principals) @($rules.IdentityReference.Value))) {
    throw 'Unexpected access to the Console fixture.'
}
foreach ($rule in $rules) {
    if ($rule.IsInherited -or $rule.AccessControlType -ne 'Allow' -or $rule.FileSystemRights -ne 'FullControl' -or
        $rule.InheritanceFlags -ne 'ContainerInherit,ObjectInherit' -or $rule.PropagationFlags -ne 'None') {
        throw 'Fixture permissions did not propagate as expected.'
    }
}
