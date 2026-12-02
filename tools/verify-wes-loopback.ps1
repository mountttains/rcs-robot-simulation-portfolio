param(
    [string]$ExePath = 'D:\Projects\RcsRobotSimulation\src\RobotSim.WinForms\bin\Debug\net10.0-windows10.0.19041.0\RobotSim.WinForms.exe',
    [int]$Port = 5199,
    [int]$TcpEventPort = 5200,
    [int]$UdpObservationPort = 5201
)

$ErrorActionPreference = 'Stop'
$base = "http://127.0.0.1:$Port"

if (-not (Test-Path -LiteralPath $ExePath)) {
    throw "未找到可执行文件：$ExePath"
}

$udpReceiver = [System.Net.Sockets.UdpClient]::new(
    [System.Net.IPEndPoint]::new(
        [System.Net.IPAddress]::Loopback,
        $UdpObservationPort))
$udpReceiver.Client.ReceiveTimeout = 5000

$process = Start-Process -FilePath $ExePath `
    -ArgumentList @(
        '--wes-loopback', $Port.ToString(),
        '--wes-tcp-events', $TcpEventPort.ToString(),
        '--wes-udp-observations', $UdpObservationPort.ToString()) `
    -PassThru `
    -WindowStyle Normal

try {
    $capabilities = $null
    for ($attempt = 0; $attempt -lt 60; $attempt++) {
        Start-Sleep -Milliseconds 250
        try {
            $capabilities = Invoke-RestMethod `
                -Uri "$base/api/v1/system/capabilities" `
                -TimeoutSec 2
            break
        }
        catch {
        }
    }

    if ($null -eq $capabilities) {
        throw 'WES loopback did not start within 15 seconds.'
    }
    Write-Host '[smoke] HTTP ready'

    $requestId = 'smoke-' + [Guid]::NewGuid().ToString('N')
    $externalId = 'W-' + [Guid]::NewGuid().ToString('N')
    $commonHeaders = @{
        'X-Protocol-Version' = '1.0'
        'X-Schema-Version' = '1'
        'X-Correlation-Id' = [Guid]::NewGuid().ToString('N')
    }
    $writeHeaders = $commonHeaders.Clone()
    $writeHeaders['Idempotency-Key'] = $requestId

    $body = @{
        requestId = $requestId
        externalTaskId = $externalId
        pickupStationId = 'P1'
        dropStationId = 'D1'
        priority = 1
        deadline = $null
        requestedAt = [DateTimeOffset]::UtcNow.ToString('o')
        metadata = @{ source = 'process-smoke' }
    } | ConvertTo-Json -Depth 4

    $created = Invoke-RestMethod `
        -Uri "$base/api/v1/tasks" `
        -Method Post `
        -Headers $writeHeaders `
        -ContentType 'application/json' `
        -Body $body
    $replayed = Invoke-RestMethod `
        -Uri "$base/api/v1/tasks" `
        -Method Post `
        -Headers $writeHeaders `
        -ContentType 'application/json' `
        -Body $body
    $task = Invoke-RestMethod `
        -Uri "$base/api/v1/tasks/$externalId" `
        -Headers $commonHeaders
    $cancelHeaders = $commonHeaders.Clone()
    $cancelHeaders['Idempotency-Key'] = 'cancel-' + [Guid]::NewGuid().ToString('N')
    $cancelled = Invoke-RestMethod `
        -Uri "$base/api/v1/tasks/$externalId" `
        -Method Delete `
        -Headers $cancelHeaders
    $cancelledTask = Invoke-RestMethod `
        -Uri "$base/api/v1/tasks/$externalId" `
        -Headers $commonHeaders
    Write-Host '[smoke] HTTP create/replay/query/cancel complete'
    $robots = Invoke-RestMethod `
        -Uri "$base/api/v1/robots" `
        -Headers $commonHeaders
    $metrics = Invoke-RestMethod `
        -Uri "$base/api/v1/metrics/summary" `
        -Headers $commonHeaders

    $tcp = [System.Net.Sockets.TcpClient]::new()
    $tcp.Connect('127.0.0.1', $TcpEventPort)
    $stream = $tcp.GetStream()
    $stream.ReadTimeout = 5000
    $stream.WriteTimeout = 5000
    $writer = [System.IO.StreamWriter]::new(
        $stream,
        [System.Text.UTF8Encoding]::new($false),
        1024,
        $true)
    $writer.AutoFlush = $true
    $reader = [System.IO.StreamReader]::new($stream)
    $writer.WriteLine('{"protocolVersion":"1.0","schemaVersion":1,"cursor":0,"follow":false}')
    $tcpResponse = $reader.ReadLine() | ConvertFrom-Json
    Write-Host '[smoke] TCP event query complete'
    $reader.Dispose()
    $writer.Dispose()
    $stream.Dispose()
    $tcp.Dispose()

    $udpRemote = [System.Net.IPEndPoint]::new(
        [System.Net.IPAddress]::Any,
        0)
    $udpBytes = $udpReceiver.Receive([ref]$udpRemote)
    Write-Host '[smoke] UDP observation received'
    $udpPayload = [System.Text.Encoding]::UTF8.GetString($udpBytes) |
        ConvertFrom-Json
    $forgedExternalId = 'UDP-CONTROL-' + [Guid]::NewGuid().ToString('N')
    $forgedCommand = @{
        messageType = 'createTask'
        protocolMajor = 1
        schemaVersion = 1
        externalTaskId = $forgedExternalId
        pickupStationId = 'P1'
        dropStationId = 'D1'
    } | ConvertTo-Json -Depth 3
    $forgedCancel = @{
        messageType = 'cancelTask'
        protocolMajor = 1
        schemaVersion = 1
        externalTaskId = $externalId
    } | ConvertTo-Json -Depth 3
    $forgedBytes = [System.Text.Encoding]::UTF8.GetBytes($forgedCommand)
    $forgedCancelBytes =
        [System.Text.Encoding]::UTF8.GetBytes($forgedCancel)
    [void]$udpReceiver.SendAsync(
        $forgedBytes,
        $udpRemote).GetAwaiter().GetResult()
    [void]$udpReceiver.SendAsync(
        $forgedCancelBytes,
        $udpRemote).GetAwaiter().GetResult()
    Start-Sleep -Milliseconds 500

    $forgedTaskResponse = Invoke-WebRequest `
        -Uri "$base/api/v1/tasks/$forgedExternalId" `
        -Headers $commonHeaders `
        -TimeoutSec 2 `
        -SkipHttpErrorCheck
    $forgedTaskStatus = $forgedTaskResponse.StatusCode
    $taskAfterUdp = Invoke-RestMethod `
        -Uri "$base/api/v1/tasks/$externalId" `
        -Headers $commonHeaders
    $udpAfterControl = $udpReceiver.Receive([ref]$udpRemote)
    $udpAfterControlPayload =
        [System.Text.Encoding]::UTF8.GetString($udpAfterControl) |
        ConvertFrom-Json
    Write-Host '[smoke] UDP control packet ignored; observation stream continues'

    $results = [ordered]@{
        'DevelopmentLoopback profile visible' = $capabilities.profile -eq 'DevelopmentLoopback'
        'Task accepted' = $created.accepted -eq $true
        'Replay returns same RCS task' = $replayed.rcsTaskId -eq $created.rcsTaskId
        'Task query reaches sorting dispatcher' = $task.rcsTaskId -eq $created.rcsTaskId
        'Cancel reaches sorting dispatcher' = $cancelled.accepted -eq $true -and $cancelledTask.state -eq 'Cancelled'
        'Robot query returns snapshot array' = $robots.Count -gt 0
        'Metrics use rcs-metrics-v1' = $metrics.schemaVersion -eq 'rcs-metrics-v1'
        'TCP reliable events are observable' = $tcpResponse.status -eq 'OK' -and $tcpResponse.events.Count -ge 2
        'UDP publisher sends robotObservation' = $udpPayload.messageType -eq 'robotObservation'
        'UDP control cannot create or mutate tasks' =
            $forgedTaskStatus -eq 404 -and
            $taskAfterUdp.state -eq $cancelledTask.state -and
            $udpAfterControlPayload.messageType -eq 'robotObservation'
        'Process remains alive' = -not $process.HasExited
    }
}
finally {
    $udpReceiver.Dispose()
    if (-not $process.HasExited) {
        Stop-Process -Id $process.Id -Force
    }
}

Write-Host '=== WES loopback process smoke ==='
$allPassed = $true
foreach ($name in $results.Keys) {
    $passed = $results[$name]
    if (-not $passed) {
        $allPassed = $false
    }

    Write-Host ("  {0,-40} {1}" -f $name, $(if ($passed) { 'PASS' } else { 'FAIL' }))
}

if (-not $allPassed) {
    exit 1
}

Write-Host 'ALL PASS'
