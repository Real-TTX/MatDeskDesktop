# Presses a button of a window of a running program through UI Automation - the end-to-end test of QuickDesk uses it to say "Zulassen" to the question at the screen
# (nobody sits there). Windows only.
#
#   Press-Button.ps1 -ProcessId <pid> -Name Zulassen [-Seconds 60]
#
# Exit code 0: pressed; 1: no such button within the time.
param(
    [Parameter(Mandatory = $true)][int]$ProcessId,
    [Parameter(Mandatory = $true)][string]$Name,
    [int]$Seconds = 60
)

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$root = [System.Windows.Automation.AutomationElement]::RootElement
$ofProcess = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $ProcessId)
$named = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $Name)
$isButton = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button)
$button = New-Object System.Windows.Automation.AndCondition($named, $isButton)

$until = (Get-Date).AddSeconds($Seconds)
while ((Get-Date) -lt $until) {
    foreach ($window in $root.FindAll([System.Windows.Automation.TreeScope]::Children, $ofProcess)) {
        $found = $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $button)
        if ($null -ne $found) {
            $found.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
            exit 0
        }
    }

    Start-Sleep -Milliseconds 300
}

exit 1
