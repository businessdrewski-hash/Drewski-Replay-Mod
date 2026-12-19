function Wait-Conversion($task, [string]$label) {
    $next = 0
    while (!$task.Work.IsCompleted) {
        if ($task.Clock.Elapsed.TotalSeconds -ge $next) {
            $amount = if ($task -is [Bellum.ReplayConverter]) {
                '{0:N0} / {1:N0} MiB' -f ($task.BytesRead/1MB),($task.TotalBytes/1MB)
            } else { '{0}%' -f $task.Percent }
            Write-Host "$label - $($task.Stage) - $amount"
            $next += 5
        }
        Start-Sleep -Milliseconds 150
    }
    $task.Finish()
}
