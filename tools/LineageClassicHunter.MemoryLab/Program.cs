using LineageClassicHunter.Abstractions.MemoryInspection;
using LineageClassicHunter.MemoryInspection.DependencyInjection;
using LineageClassicHunter.MemoryLab;
using Microsoft.Extensions.DependencyInjection;

using var services = new ServiceCollection().AddProcessMemoryAccess().BuildServiceProvider();
using var shell = new MemoryLabShell(
    services.GetRequiredService<IProcessMemoryProvider>(),
    services.GetRequiredService<IMemoryScanner>(),
    Console.Out);

Console.WriteLine("MemoryLab: read-only process memory analysis. Type 'help' for commands.");

// Optional: memlab <pid|name> attaches immediately.
if (args.Length > 0)
{
    shell.Execute("attach " + string.Join(' ', args));
}

Console.CancelKeyPress += (_, e) =>
{
    // Ctrl+C cancels the running command instead of closing the tool.
    e.Cancel = shell.CancelCurrentCommand();
};

while (true)
{
    Console.Write(shell.Prompt);
    var line = Console.ReadLine();
    if (line is null || !shell.Execute(line))
    {
        break;
    }
}
