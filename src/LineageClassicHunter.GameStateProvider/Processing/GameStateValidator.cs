using System.Globalization;
using LineageClassicHunter.Abstractions.GameState;

namespace LineageClassicHunter.GameStateProvider.Processing;

/// <summary>
/// Validates merged data. Impossible values are removed (Error) so they never reach the decision layer;
/// suspicious but usable values are kept (Warning).
/// </summary>
internal static class GameStateValidator
{
    public static (PlayerState Player, IReadOnlyList<MonsterState> Monsters) Validate(
        PlayerState player,
        IReadOnlyList<MonsterState> monsters,
        List<StateValidationIssue> issues)
    {
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(monsters);
        ArgumentNullException.ThrowIfNull(issues);

        return (ValidatePlayer(player, issues), ValidateMonsters(monsters, issues));
    }

    /// <summary>Ready requires a running client with a window, core player data, and no errors.</summary>
    public static GameStateStatus DetermineStatus(bool anyProviderAvailable, ClientState client, PlayerState player, IReadOnlyList<StateValidationIssue> issues)
    {
        if (!anyProviderAvailable || !client.IsProcessRunning)
        {
            return GameStateStatus.Unavailable;
        }

        var hasCorePlayerData = player.Hp is not null && player.MaxHp is not null && player.Position is not null;
        var hasErrors = issues.Any(i => i.Severity == ValidationSeverity.Error);
        return client.IsWindowAvailable && hasCorePlayerData && !hasErrors ? GameStateStatus.Ready : GameStateStatus.Partial;
    }

    private static PlayerState ValidatePlayer(PlayerState player, List<StateValidationIssue> issues)
    {
        var result = player;

        if (player.MaxHp is <= 0)
        {
            Reject("Player.MaxHp", $"MaxHp {player.MaxHp} must be positive.");
            result = result with { MaxHp = null };
        }

        if (player.Hp is < 0)
        {
            Reject("Player.Hp", $"Hp {player.Hp} must not be negative.");
            result = result with { Hp = null };
        }
        else if (result.Hp is { } hp && result.MaxHp is { } maxHp && hp > maxHp)
        {
            Warn("Player.Hp", $"Hp {hp} exceeds MaxHp {maxHp}.");
        }

        if (player.MaxMp is < 0)
        {
            Reject("Player.MaxMp", $"MaxMp {player.MaxMp} must not be negative.");
            result = result with { MaxMp = null };
        }

        if (player.Mp is < 0)
        {
            Reject("Player.Mp", $"Mp {player.Mp} must not be negative.");
            result = result with { Mp = null };
        }
        else if (result.Mp is { } mp && result.MaxMp is { } maxMp && mp > maxMp)
        {
            Warn("Player.Mp", $"Mp {mp} exceeds MaxMp {maxMp}.");
        }

        if (player.Level is <= 0)
        {
            Reject("Player.Level", $"Level {player.Level} must be positive.");
            result = result with { Level = null };
        }

        if (player.Position is { IsFinite: false })
        {
            Reject("Player.Position", "Position is not a finite coordinate.");
            result = result with { Position = null };
        }

        return result;

        void Reject(string subject, string message) =>
            issues.Add(new StateValidationIssue(ValidationSeverity.Error, subject, message));

        void Warn(string subject, string message) =>
            issues.Add(new StateValidationIssue(ValidationSeverity.Warning, subject, message));
    }

    private static List<MonsterState> ValidateMonsters(IReadOnlyList<MonsterState> monsters, List<StateValidationIssue> issues)
    {
        var seen = new HashSet<long>();
        var valid = new List<MonsterState>(monsters.Count);

        foreach (var monster in monsters)
        {
            var subject = string.Create(CultureInfo.InvariantCulture, $"Monster[{monster.Id}]");
            if (!monster.Position.IsFinite)
            {
                issues.Add(new StateValidationIssue(ValidationSeverity.Error, subject, "Position is not a finite coordinate; monster dropped."));
                continue;
            }

            if (monster.HpRatio is < 0 or > 1)
            {
                issues.Add(new StateValidationIssue(ValidationSeverity.Error, subject, "HpRatio must be within 0..1; monster dropped."));
                continue;
            }

            if (!seen.Add(monster.Id))
            {
                issues.Add(new StateValidationIssue(ValidationSeverity.Warning, subject, "Duplicate monster ID; later entry ignored."));
                continue;
            }

            valid.Add(monster);
        }

        return valid;
    }
}
