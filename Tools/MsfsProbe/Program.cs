namespace MsfsProbe;

internal static class Program
{
    private static int Main(string[] args)
    {
        ProbeOptions options;
        try
        {
            options = ProbeOptions.Parse(args);
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine(ex.Message);
            Console.Error.WriteLine();
            Console.Error.WriteLine(ProbeOptions.Usage);
            return 2;
        }
        if (options.ShowHelp)
        {
            Console.WriteLine(ProbeOptions.Usage);
            return 0;
        }

        PmdgLayout? layout = null;
        if (options.PmdgHeaderPath is not null)
        {
            try
            {
                layout = PmdgHeader.Parse(File.ReadAllText(options.PmdgHeaderPath), options.PmdgStruct).WithUndocumentedValues();
            }
            catch (Exception ex) when (ex is IOException or FormatException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Cannot read the PMDG header {options.PmdgHeaderPath}: {ex.Message}");
                return 1;
            }
        }

        if (options.PrintLayout)
        {
            if (layout is null)
            {
                Console.Error.WriteLine("--print-layout needs --pmdg-header.");
                return 2;
            }
            Console.WriteLine($"{layout.StructName}: {layout.Fields.Count} values, {layout.Size} bytes, pack {layout.Pack}");
            foreach (var f in layout.Fields)
                Console.WriteLine($"{f.Offset,5}  {f.Size,3}  {f.Kind,-5}  {f.Name}");
            foreach (var (name, value) in layout.Defines.Where(d => d.Key.StartsWith("EVT_", StringComparison.Ordinal)).OrderBy(d => d.Value))
                Console.WriteLine($"event {name} = {value}");
            return 0;
        }

        using var log = new ProbeLog(options.LogDirectory);
        log.Write($"MSFS probe. Log file: {log.FilePath}");
        log.Write("Keys: M = add a note, S = summary, E = send events, Q = quit.");
        SimConnectConfig.Prepare(options, log);

        using var stop = new CancellationTokenSource();
        // First Ctrl+C: stop and write the summary. Second: exit at once (a remote connect attempt can block ~20 s).
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = !stop.IsCancellationRequested;
            stop.Cancel();
        };

        using var probe = new Probe(options, layout, log);
        probe.Run(stop.Token);
        log.Write($"Done. Log file: {log.FilePath}");
        return 0;
    }
}
