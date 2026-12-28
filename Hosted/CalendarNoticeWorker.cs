using Microsoft.Extensions.Options;
using ProjectManagement.Configuration;
using ProjectManagement.Services.Admin;
using ProjectManagement.Services.Calendar;

namespace ProjectManagement.Hosted;

/// <summary>
/// Sends the morning notice about coming events (<see cref="CalendarNotices"/>). It looks every
/// minute but reads the database once a day; a server that was off at the hour sends the notice
/// when it is back.
/// </summary>
public sealed class CalendarNoticeWorker : BackgroundService
{
    private const string WorkerKey = "calendar-notices";
    private static readonly TimeSpan Look = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan AfterFailure = TimeSpan.FromMinutes(5);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TimeProvider _time;
    private readonly ILogger<CalendarNoticeWorker> _logger;
    private readonly IAdminWorkerStatusRegistry? _status;
    private DateOnly? _settled;
    private bool _waiting;

    public CalendarNoticeWorker(
        IServiceScopeFactory scopeFactory,
        ILogger<CalendarNoticeWorker> logger,
        IAdminWorkerStatusRegistry? status = null,
        TimeProvider? time = null)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _status = status;
        _time = time ?? TimeProvider.System;
        _status?.Register(WorkerKey, "Event notices", TimeSpan.FromHours(24));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var wait = Look;
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                _status?.MarkFailed(WorkerKey, exception);
                _logger.LogError(exception, "The morning notice about coming events could not be sent; it is tried again.");
                wait = AfterFailure;
            }

            try
            {
                await Task.Delay(wait, _time, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    internal async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        var today = DateOnly.FromDateTime(ProjectManagement.Infrastructure.IstClock.ToIst(_time.GetUtcNow().UtcDateTime));
        if (_settled == today) return;

        using var scope = _scopeFactory.CreateScope();
        if (!scope.ServiceProvider.GetRequiredService<IOptionsMonitor<CalendarNoticeOptions>>().CurrentValue.Enabled)
        {
            _status?.MarkSwitchedOff(WorkerKey, "No event notices are sent until this is switched on");
            return;
        }

        var (settled, recipients) = await scope.ServiceProvider.GetRequiredService<CalendarNotices>().QueueMorningAsync(cancellationToken);
        if (!settled)
        {
            // Once, so a restart in the night does not show as a job that never ran.
            if (!_waiting) _status?.MarkSucceeded(WorkerKey, "Waiting for the morning");
            _waiting = true;
            return;
        }

        _settled = today;
        _status?.MarkStarted(WorkerKey);
        _status?.MarkSucceeded(WorkerKey, recipients == 0 ? "No notice needed" : $"Told {recipients} {(recipients == 1 ? "person" : "people")} about coming events");
        if (recipients > 0) _logger.LogInformation("Queued the notice about coming events for {Count} people.", recipients);
    }
}
