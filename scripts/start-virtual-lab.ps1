param(
    [string]$HostAddress = "127.0.0.1",
    [int]$ModbusPort = 1502,
    [int]$UnitId = 1,
    [int]$McPort = 5002,
    [int]$FinsPort = 9600,
    [int]$S7Port = 1102,
    [int]$TcpPort = 19000,
    [switch]$SkipModbus
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$modbusDir = Join-Path $repoRoot "tools\virtual-plc\modbus"
$mcFinsDir = Join-Path $repoRoot "tools\virtual-plc\mc-fins"
$s7Dir = Join-Path $repoRoot "tools\virtual-plc\s7"
$tcpDir = Join-Path $repoRoot "tools\virtual-plc\tcp"

function Resolve-PythonCommand {
    foreach ($candidate in @("python", "python3")) {
        $cmd = Get-Command $candidate -ErrorAction SilentlyContinue
        if ($cmd) {
            return $cmd.Source
        }
    }
    throw "Python 3 not found in PATH. Please install Python 3 and retry."
}

function Test-PythonHasPymodbus {
    param([string]$PythonPath)
    $previous = $ErrorActionPreference
    try {
        $ErrorActionPreference = "Continue"
        & $PythonPath -c "import pymodbus" *> $null
        return ($LASTEXITCODE -eq 0)
    }
    catch {
        return $false
    }
    finally {
        $ErrorActionPreference = $previous
    }
}

$pythonCmd = Resolve-PythonCommand
$startedProcesses = New-Object System.Collections.Generic.List[System.Diagnostics.Process]
$modbusStatus = "SKIPPED"

try {
    if (-not $SkipModbus) {
        $venvPython = Join-Path $modbusDir ".venv\Scripts\python.exe"
        $modbusPython = $null
        if ((Test-Path $venvPython) -and (Test-PythonHasPymodbus -PythonPath $venvPython)) {
            $modbusPython = $venvPython
        }
        elseif (Test-PythonHasPymodbus -PythonPath $pythonCmd) {
            $modbusPython = $pythonCmd
        }

        if ($modbusPython) {
            $modbusProc = Start-Process `
                -FilePath $modbusPython `
                -ArgumentList @(
                    "virtual_plc_modbus.py",
                    "--host", $HostAddress,
                    "--port", "$ModbusPort",
                    "--unit-id", "$UnitId"
                ) `
                -WorkingDirectory $modbusDir `
                -NoNewWindow `
                -PassThru
            $startedProcesses.Add($modbusProc)
            $modbusStatus = "RUNNING"
        }
        else {
            Write-Warning "pymodbus 未安装，跳过 Modbus TCP (${HostAddress}:${ModbusPort})。如需启用请运行: pip install -r tools\virtual-plc\modbus\requirements.txt"
            $modbusStatus = "SKIPPED (missing pymodbus)"
        }
    }
    else {
        $modbusStatus = "SKIPPED (-SkipModbus)"
    }

    $mcFinsProc = Start-Process `
        -FilePath $pythonCmd `
        -ArgumentList @(
            "virtual_plc_mc_fins.py",
            "--host", $HostAddress,
            "--mc-port", "$McPort",
            "--fins-port", "$FinsPort"
        ) `
        -WorkingDirectory $mcFinsDir `
        -NoNewWindow `
        -PassThru
    $startedProcesses.Add($mcFinsProc)

    $s7Proc = Start-Process `
        -FilePath $pythonCmd `
        -ArgumentList @(
            "virtual_plc_s7.py",
            "--host", $HostAddress,
            "--port", "$S7Port"
        ) `
        -WorkingDirectory $s7Dir `
        -NoNewWindow `
        -PassThru
    $startedProcesses.Add($s7Proc)

    $tcpProc = Start-Process `
        -FilePath $pythonCmd `
        -ArgumentList @(
            "virtual_tcp_peer.py",
            "--host", $HostAddress,
            "--port", "$TcpPort"
        ) `
        -WorkingDirectory $tcpDir `
        -NoNewWindow `
        -PassThru
    $startedProcesses.Add($tcpProc)

    Start-Sleep -Milliseconds 400

    if ($mcFinsProc.HasExited) {
        throw "Virtual MC/FINS PLC failed to start (check if ports $McPort / $FinsPort are already in use)."
    }
    if ($s7Proc.HasExited) {
        throw "Virtual S7 PLC failed to start (check if port $S7Port is already in use)."
    }
    if ($tcpProc.HasExited) {
        throw "Virtual TCP Peer failed to start (check if port $TcpPort is already in use)."
    }

    Write-Host ""
    Write-Host "================================================================================"
    Write-Host " ClearVision Virtual PLC & TCP Lab (Press Ctrl+C to stop all services)"
    Write-Host "================================================================================"
    Write-Host (" {0,-11} {1,-16} {2,-24} {3}" -f "Profile", "Protocol", "Endpoint", "Status")
    Write-Host " ----------- ---------------- ------------------------ -------------------------"
    Write-Host (" {0,-11} {1,-16} {2,-24} {3}" -f "lab-modbus", "Modbus TCP", "${HostAddress}:${ModbusPort} (Unit=$UnitId)", $modbusStatus)
    Write-Host (" {0,-11} {1,-16} {2,-24} {3}" -f "lab-mc", "Mitsubishi MC", "${HostAddress}:${McPort}", "RUNNING")
    Write-Host (" {0,-11} {1,-16} {2,-24} {3}" -f "lab-fins", "Omron FINS/TCP", "${HostAddress}:${FinsPort}", "RUNNING")
    Write-Host (" {0,-11} {1,-16} {2,-24} {3}" -f "lab-s7", "Siemens S7", "${HostAddress}:${S7Port}", "RUNNING")
    Write-Host (" {0,-11} {1,-16} {2,-24} {3}" -f "lab-tcp", "TCP Peer (CRLF)", "${HostAddress}:${TcpPort}", "RUNNING")
    Write-Host "--------------------------------------------------------------------------------"
    Write-Host " Quick Point / Command Map:"
    Write-Host "   lab-modbus : HR0(Cmd), HR1(Status), HR10(Result, init=1234), HR2/3/4, Coil1/2"
    Write-Host "   lab-mc     : D0=0x1234 (probe), D100(Result), D101(DefectCount)"
    Write-Host "   lab-fins   : DM0=0x1234 (probe), DM100(Result), DM101(DefectCount), Node 1/2"
    Write-Host "   lab-s7     : DB1.DBW0=0x1234 (probe), VW100=0x5678, MW0=0x1234, V/DB/M/I/Q"
    Write-Host "   lab-tcp    : PING->PONG | TRIG/TRIGGER->START | RESULT,...->ACK:<msg>"
    Write-Host "================================================================================"
    Write-Host ""

    while ($true) {
        Start-Sleep -Milliseconds 300
        $alive = @($startedProcesses | Where-Object { $_ -and -not $_.HasExited })
        if ($alive.Count -eq 0) {
            break
        }
    }
}
finally {
    if ($startedProcesses.Count -gt 0) {
        Write-Host ""
        Write-Host "[LAB] Stopping virtual PLC & TCP peer processes..."
        foreach ($proc in $startedProcesses) {
            if ($proc -and -not $proc.HasExited) {
                Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
            }
        }
        Write-Host "[LAB] All virtual services stopped."
    }
}
