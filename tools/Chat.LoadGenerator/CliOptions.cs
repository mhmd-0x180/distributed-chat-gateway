namespace Chat.LoadGenerator;

public sealed class CliOptions
{
    public List<string> Targets { get; } = new();
    public int Users { get; set; } = 100;
    public int DmPairs { get; set; } = 50;
    public int ChannelListeners { get; set; } = 0;
    public int Posters { get; set; } = 0;
    public double PostRate { get; set; } = 5.0;
    public double DmRate { get; set; } = 50.0;
    public int MsgSize { get; set; } = 64;
    public int RampPerSec { get; set; } = 100;
    public int DurationSeconds { get; set; } = 30;
    public string Scenario { get; set; } = "dm-only";
    public string ResultsDir { get; set; } = "results";
    public bool SameProcessClock { get; set; } = true;
    public bool ResetSeed { get; set; } = false;

    public static CliOptions Parse(string[] args)
    {
        var opts = new CliOptions();

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (!arg.StartsWith("--", StringComparison.Ordinal))
            {
                continue;
            }

            string key;
            string? val = null;
            var eq = arg.IndexOf('=');
            if (eq > 0)
            {
                key = arg[..eq].ToLowerInvariant();
                val = arg[(eq + 1)..];
            }
            else
            {
                key = arg.ToLowerInvariant();
                if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    val = args[++i];
                }
            }

            switch (key)
            {
                case "--target":
                    if (!string.IsNullOrWhiteSpace(val))
                    {
                        foreach (var part in val.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        {
                            opts.Targets.Add(part.TrimEnd('/'));
                        }
                    }
                    break;
                case "--users":
                    opts.Users = ParseInt(val, opts.Users);
                    break;
                case "--dm-pairs":
                    opts.DmPairs = ParseInt(val, opts.DmPairs);
                    break;
                case "--channel-listeners":
                    opts.ChannelListeners = ParseInt(val, opts.ChannelListeners);
                    break;
                case "--posters":
                    opts.Posters = ParseInt(val, opts.Posters);
                    break;
                case "--post-rate":
                    opts.PostRate = ParseDouble(val, opts.PostRate);
                    break;
                case "--dm-rate":
                    opts.DmRate = ParseDouble(val, opts.DmRate);
                    break;
                case "--msg-size":
                    opts.MsgSize = Math.Max(32, ParseInt(val, opts.MsgSize));
                    break;
                case "--ramp-per-sec":
                    opts.RampPerSec = Math.Max(1, ParseInt(val, opts.RampPerSec));
                    break;
                case "--duration":
                    opts.DurationSeconds = Math.Max(1, ParseInt(val, opts.DurationSeconds));
                    break;
                case "--scenario":
                    if (!string.IsNullOrWhiteSpace(val)) opts.Scenario = val.ToLowerInvariant();
                    break;
                case "--results-dir":
                    if (!string.IsNullOrWhiteSpace(val)) opts.ResultsDir = val;
                    break;
                case "--same-process":
                    opts.SameProcessClock = val is null || bool.Parse(val);
                    break;
                case "--reset":
                    opts.ResetSeed = val is null || bool.Parse(val);
                    break;
            }
        }

        if (opts.Targets.Count == 0)
        {
            opts.Targets.Add("http://localhost:5000");
        }

        if (opts.Users < opts.DmPairs * 2)
        {
            opts.Users = opts.DmPairs * 2;
        }

        return opts;
    }

    private static int ParseInt(string? val, int fallback) =>
        int.TryParse(val, out var parsed) ? parsed : fallback;

    private static double ParseDouble(string? val, double fallback) =>
        double.TryParse(val, System.Globalization.CultureInfo.InvariantCulture, out var parsed) ? parsed : fallback;
}
