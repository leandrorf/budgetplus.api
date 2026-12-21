using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Expense.Tracking.Reporting.Api.Setup;
using Expense.Tracking.Reporting.Application.Projection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Expense.Tracking.Reporting.IntegrationTests;

/// <summary>BETA-10: o check da projecao parada, com o relogio na mao.</summary>
public sealed class ProjectionHealthCheckTests : IDisposable
{
    private static readonly ProjectionHealthOptions Options = new(TimeSpan.FromMinutes(5));

    private readonly ManualClock _clock = new();
    private readonly TestMeterFactory _meters = new();
    private readonly ProjectionStatus _status;

    public ProjectionHealthCheckTests() => _status = new ProjectionStatus(_meters, _clock);

    [Fact]
    public async Task IsHealthy_RightAfterStart_BeforeTheFirstRead()
    {
        _clock.Advance(TimeSpan.FromMinutes(5));

        Assert.Equal(HealthStatus.Healthy, await CheckAsync());
    }

    [Fact]
    public async Task IsUnhealthy_WhenNoReadSucceedsSinceStart()
    {
        _clock.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1));

        Assert.Equal(HealthStatus.Unhealthy, await CheckAsync());
    }

    [Fact]
    public async Task IsUnhealthy_WhenTheLastReadIsTooOld_AndRecoversOnTheNextRead()
    {
        _clock.Advance(TimeSpan.FromHours(1));
        _status.Record(new ProjectionBatchResult(Applied: 0, Skipped: 0, Checkpoint: 10, HeadSequence: 10));
        Assert.Equal(HealthStatus.Healthy, await CheckAsync());

        _clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(HealthStatus.Healthy, await CheckAsync());

        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(HealthStatus.Unhealthy, await CheckAsync());

        _status.Record(new ProjectionBatchResult(Applied: 3, Skipped: 0, Checkpoint: 13, HeadSequence: 13));
        Assert.Equal(HealthStatus.Healthy, await CheckAsync());
    }

    public void Dispose()
    {
        _status.Dispose();
        _meters.Dispose();
    }

    private async Task<HealthStatus> CheckAsync() =>
        (await new ProjectionHealthCheck(_status, Options).CheckHealthAsync(new HealthCheckContext())).Status;

    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    private sealed class TestMeterFactory : IMeterFactory
    {
        private readonly List<Meter> _meters = [];

        public Meter Create(MeterOptions options)
        {
            var meter = new Meter(options);
            _meters.Add(meter);
            return meter;
        }

        public void Dispose() => _meters.ForEach(meter => meter.Dispose());
    }
}

/// <summary>BETA-10: com o worker ligado, <c>/health/projection</c> confere a projecao, e a prontidao nao.</summary>
public sealed class ProjectionHealthEndpointTests(ProjectionWorkerTests.WorkerFactory factory)
    : IClassFixture<ProjectionWorkerTests.WorkerFactory>
{
    private readonly ProjectionWorkerTests.WorkerFactory _factory = factory;

    [Fact]
    public async Task ProjectionHealth_ChecksTheWorker_AndReadinessDoesNot()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/health/projection");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Healthy", body.GetProperty("status").GetString());
        var checks = body.GetProperty("checks");
        Assert.Equal("Healthy", checks.GetProperty("projection").GetProperty("status").GetString());
        Assert.Single(checks.EnumerateObject());

        // Uma queda do transactions nao pode tirar o reporting da prontidao: o check fica so no /health/projection.
        var ready = await client.GetFromJsonAsync<JsonElement>("/health/ready");
        Assert.False(ready.GetProperty("checks").TryGetProperty("projection", out _));
    }
}
