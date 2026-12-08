using WPIC.Services;

// Read-only check: build an index from a real external driver pack without installing anything.
// Аргументы-флаги (например, --nologo от dotnet run) пропускаем: путь — первый позиционный.
var positional = args.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToArray();
var root = positional.Length > 0 ? positional[0] : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../..", "Drivers_26.8_LAN"));
var seven = DriverPackService.FindExtractor();
Console.WriteLine("root: " + root);
Console.WriteLine("external layout: " + DriverPackService.IsExternalPack(root));
var watch = System.Diagnostics.Stopwatch.StartNew();
var logs = new List<string>();
var index = await DriverPackIndex.LoadExternalAsync(root, seven, new Progress<string>(l => logs.Add(l)));
Console.WriteLine($"elapsed: {watch.ElapsedMilliseconds} ms, keys: {index.Count}");
foreach (var line in logs) Console.WriteLine(line);

var host = await Task.Run(DriverPackService.GetNetworkDevices);
foreach (var device in host.Where(d => d.IsNetClass || d.ErrorCode != 0))
{
    var match = index.Match(device.Hwids, DriverPackService.IsWindows11);
    Console.WriteLine($"{device.Name} code={device.ErrorCode} -> {match.Count} candidate(s)");
    foreach (var row in match)
        Console.WriteLine($"   {row.InfPath} | {row.DateVersion} | {row.DeviceName}");
}