using System.Globalization;
using Cclean.Planning;

namespace Cclean.Cli;

public static class CliParser
{
    private static readonly HashSet<string> ScanAllowedOptions =
        ["--wiztree-csv", "--root", "--depth", "--db", "--config", "--machine"];

    private static readonly HashSet<string> DriftAllowedOptions =
        ["--since", "--out", "--db", "--config", "--machine"];

    private static readonly HashSet<string> PlanAllowedOptions =
        ["--tier", "--out", "--config", "--machine"];

    private static readonly HashSet<string> ApplyAllowedOptions =
        ["--audit-out", "--config", "--machine"];

    public static CliParseOutcome Parse(string[] arguments)
    {
        if (arguments.Length == 0 || IsHelpToken(arguments[0]))
        {
            return new CliParseOutcome(new HelpCommand(), null);
        }

        string subcommand = arguments[0].ToLowerInvariant();
        string[] remainder = arguments[1..];
        if (remainder.Any(IsHelpToken))
        {
            return new CliParseOutcome(new HelpCommand(), null);
        }

        return subcommand switch
        {
            "scan" => ParseScanCommand(remainder),
            "drift" => ParseDriftCommand(remainder),
            "plan" => ParsePlanCommand(remainder),
            "apply" => ParseApplyCommand(remainder),
            "help" => new CliParseOutcome(new HelpCommand(), null),
            _ => new CliParseOutcome(null, $"Unknown command '{arguments[0]}'. Run 'cclean --help' for usage.")
        };
    }

    private static CliParseOutcome ParseScanCommand(string[] args)
    {
        ParsedArguments parsed = ParseOptionsOnly(args, ScanAllowedOptions, "scan");
        if (parsed.Error is not null)
        {
            return new CliParseOutcome(null, parsed.Error);
        }

        int? parsedDepth = null;
        if (parsed.Options.TryGetValue("--depth", out string? rawDepth))
        {
            if (!int.TryParse(rawDepth, NumberStyles.Integer, CultureInfo.InvariantCulture, out int depth) || depth < 1)
            {
                return new CliParseOutcome(null, $"Invalid --depth '{rawDepth}'; expected a positive integer.");
            }

            parsedDepth = depth;
        }

        return new CliParseOutcome(
            new ScanCommand(
                parsed.GetOptional("--wiztree-csv"),
                parsed.GetOptional("--root"),
                parsedDepth,
                parsed.GetOptional("--db"),
                parsed.GetOptional("--config"),
                parsed.GetOptional("--machine")),
            null);
    }

    private static CliParseOutcome ParseDriftCommand(string[] args)
    {
        ParsedArguments parsed = ParseOptionsOnly(args, DriftAllowedOptions, "drift");
        if (parsed.Error is not null)
        {
            return new CliParseOutcome(null, parsed.Error);
        }

        return new CliParseOutcome(
            new DriftCommand(
                parsed.GetOptional("--since"),
                parsed.GetOptional("--out"),
                parsed.GetOptional("--db"),
                parsed.GetOptional("--config"),
                parsed.GetOptional("--machine")),
            null);
    }

    private static CliParseOutcome ParsePlanCommand(string[] args)
    {
        ParsedArguments parsed = ParseOptionsOnly(args, PlanAllowedOptions, "plan");
        if (parsed.Error is not null)
        {
            return new CliParseOutcome(null, parsed.Error);
        }

        string? rawTier = parsed.GetOptional("--tier");
        if (string.IsNullOrWhiteSpace(rawTier))
        {
            return new CliParseOutcome(null, "Missing required option '--tier safe|dev|wsl' for 'plan'.");
        }

        if (!TryParseTier(rawTier, out PlanTier parsedTier))
        {
            return new CliParseOutcome(null, $"Invalid --tier '{rawTier}'; expected safe, dev, or wsl.");
        }

        return new CliParseOutcome(
            new PlanCommand(
                parsedTier,
                parsed.GetOptional("--out"),
                parsed.GetOptional("--config"),
                parsed.GetOptional("--machine")),
            null);
    }

    private static CliParseOutcome ParseApplyCommand(string[] args)
    {
        ParsedArguments parsed = ParseWithSinglePositional(args, ApplyAllowedOptions, "apply");
        if (parsed.Error is not null)
        {
            return new CliParseOutcome(null, parsed.Error);
        }

        if (string.IsNullOrWhiteSpace(parsed.PositionalArgument))
        {
            return new CliParseOutcome(null, "Missing required <plan.json> path for 'apply'.");
        }

        return new CliParseOutcome(
            new ApplyCommand(
                parsed.PositionalArgument,
                parsed.GetOptional("--audit-out"),
                parsed.GetOptional("--config"),
                parsed.GetOptional("--machine")),
            null);
    }

    private static ParsedArguments ParseOptionsOnly(
        string[] args,
        HashSet<string> allowedOptions,
        string commandName)
    {
        OptionParseState state = new(allowedOptions, commandName);
        for (int index = 0; index < args.Length; index++)
        {
            string? error = ConsumeFlagOption(args, ref index, state);
            if (error is not null)
            {
                return new ParsedArguments(state.Options, null, error);
            }
        }

        return new ParsedArguments(state.Options, null, null);
    }

    private static ParsedArguments ParseWithSinglePositional(
        string[] args,
        HashSet<string> allowedOptions,
        string commandName)
    {
        OptionParseState state = new(allowedOptions, commandName);
        string? positional = null;

        for (int index = 0; index < args.Length; index++)
        {
            string token = args[index];
            if (!token.StartsWith("--", StringComparison.Ordinal))
            {
                if (positional is not null)
                {
                    return new ParsedArguments(state.Options, null, $"Unexpected positional argument '{token}' for '{commandName}'.");
                }

                positional = token;
                continue;
            }

            string? error = ConsumeFlagOption(args, ref index, state);
            if (error is not null)
            {
                return new ParsedArguments(state.Options, null, error);
            }
        }

        return new ParsedArguments(state.Options, positional, null);
    }

    private static string? ConsumeFlagOption(string[] args, ref int index, OptionParseState state)
    {
        string flag = args[index];
        if (!flag.StartsWith("--", StringComparison.Ordinal))
        {
            return $"Unexpected argument '{flag}' for '{state.CommandName}'.";
        }

        if (!state.AllowedOptions.Contains(flag))
        {
            return $"Unknown option '{flag}' for '{state.CommandName}'.";
        }

        if (index + 1 >= args.Length)
        {
            return $"Option '{flag}' requires an argument.";
        }

        index++;
        state.Options[flag] = args[index];
        return null;
    }

    private sealed class OptionParseState(HashSet<string> allowedOptions, string commandName)
    {
        public HashSet<string> AllowedOptions { get; } = allowedOptions;
        public string CommandName { get; } = commandName;
        public Dictionary<string, string> Options { get; } = new(StringComparer.Ordinal);
    }

    private static bool TryParseTier(string rawTier, out PlanTier tier)
    {
        switch (rawTier.Trim().ToLowerInvariant())
        {
            case "safe":
                tier = PlanTier.Safe;
                return true;
            case "dev":
                tier = PlanTier.Dev;
                return true;
            case "wsl":
                tier = PlanTier.Wsl;
                return true;
            default:
                tier = default;
                return false;
        }
    }

    private static bool IsHelpToken(string token) =>
        string.Equals(token, "--help", StringComparison.OrdinalIgnoreCase)
        || string.Equals(token, "-h", StringComparison.OrdinalIgnoreCase);

    private sealed record ParsedArguments(
        Dictionary<string, string> Options,
        string? PositionalArgument,
        string? Error)
    {
        public string? GetOptional(string flagName) =>
            Options.TryGetValue(flagName, out string? found) ? found : null;
    }
}
