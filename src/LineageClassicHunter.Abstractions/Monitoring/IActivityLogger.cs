namespace LineageClassicHunter.Abstractions.Monitoring;

/// <summary>
/// Module 10 (Logging &amp; Monitoring): records hunting-domain activity
/// (targets acquired, kills, recoveries) for statistics and the dashboard.
/// </summary>
/// <remarks>
/// PROVISIONAL (Phase 1): name and responsibility are reserved; members are intentionally
/// not defined yet. Technical logging in Phase 1 uses <c>Microsoft.Extensions.Logging.ILogger&lt;T&gt;</c>
/// backed by Serilog. The contract is finalized when hunting activity exists to record.
/// No implementation exists in Phase 1.
/// </remarks>
public interface IActivityLogger;
