using Chat.LoadGenerator;

ThreadPool.SetMinThreads(workerThreads: Math.Max(64, Environment.ProcessorCount * 8), completionPortThreads: 64);

var options = CliOptions.Parse(args);

Console.WriteLine($"Chat.LoadGenerator starting: scenario={options.Scenario}, targets={string.Join(", ", options.Targets)}");

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

switch (options.Scenario)
{
    case "dm-only":
        var dmRunner = new DmScenarioRunner(options);
        await dmRunner.RunAsync(cts.Token);
        break;

    case "channel-only":
        var channelRunner = new ChannelScenarioRunner(options);
        await channelRunner.RunAsync(includeDms: false, verifyContinuity: false, cts.Token);
        break;

    case "mixed":
        var mixedRunner = new ChannelScenarioRunner(options);
        await mixedRunner.RunAsync(includeDms: true, verifyContinuity: false, cts.Token);
        break;

    case "chaos":
        var chaosRunner = new ChannelScenarioRunner(options);
        await chaosRunner.RunAsync(includeDms: true, verifyContinuity: true, cts.Token);
        break;

    default:
        Console.Error.WriteLine($"Unknown scenario '{options.Scenario}'. Valid values: dm-only, channel-only, mixed, chaos.");
        Environment.ExitCode = 1;
        break;
}
