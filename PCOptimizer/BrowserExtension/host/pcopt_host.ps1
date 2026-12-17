# PC Optimizer – native messaging host for the browser extension.
# The browser starts this (through pcopt_host.bat) and talks to it on stdin/stdout:
# each message is a 4-byte length followed by UTF-8 JSON. This script only passes each
# message to the PC Optimizer app over a local named pipe and passes the answer back.
# It holds no passwords and makes no network connections.
$ErrorActionPreference = 'Stop'

# Chrome/Edge/Brave pass the extension origin ("chrome-extension://<id>/"); Firefox passes the
# manifest path and then the extension id. The app checks it.
$origin = ''
foreach ($a in $args) { if ($a -like 'chrome-extension://*' -or $a -eq 'pcoptimizer@local') { $origin = $a; break } }

$stdin = [Console]::OpenStandardInput()
$stdout = [Console]::OpenStandardOutput()

function Read-Exact($stream, [int]$count) {
    $buf = New-Object byte[] $count
    $off = 0
    while ($off -lt $count) {
        $n = $stream.Read($buf, $off, $count - $off)
        if ($n -le 0) { return $null }
        $off += $n
    }
    return , $buf
}

function Write-Frame($stream, [byte[]]$data) {
    $stream.Write([BitConverter]::GetBytes([int]$data.Length), 0, 4)
    $stream.Write($data, 0, $data.Length)
    $stream.Flush()
}

$utf8 = New-Object System.Text.UTF8Encoding($false)
while ($true) {
    $lenBytes = Read-Exact $stdin 4
    if ($null -eq $lenBytes) { break }
    $len = [BitConverter]::ToInt32($lenBytes, 0)
    if ($len -le 0 -or $len -gt 1048576) { break }
    $msg = Read-Exact $stdin $len
    if ($null -eq $msg) { break }

    $reply = $null
    $pipe = $null
    try {
        $pipe = New-Object System.IO.Pipes.NamedPipeClientStream('.', 'PCOptimizer-Browser', [System.IO.Pipes.PipeDirection]::InOut)
        $pipe.Connect(3000)
        Write-Frame $pipe $utf8.GetBytes($origin)
        Write-Frame $pipe $msg
        $rl = Read-Exact $pipe 4
        if ($null -ne $rl) {
            $n = [BitConverter]::ToInt32($rl, 0)
            if ($n -gt 0 -and $n -le 1048576) { $reply = Read-Exact $pipe $n }
        }
    } catch {
        $reply = $null
    } finally {
        if ($null -ne $pipe) { $pipe.Dispose() }
    }
    if ($null -eq $reply) { $reply = $utf8.GetBytes('{"ok":false,"error":"app"}') }
    Write-Frame $stdout $reply
}
