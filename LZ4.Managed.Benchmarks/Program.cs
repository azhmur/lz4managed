using BenchmarkDotNet.Columns;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Diagnosers;
using BenchmarkDotNet.Exporters;
using BenchmarkDotNet.Reports;
using BenchmarkDotNet.Running;
using LZ4.Managed.Benchmarks;

// BenchmarkDotNet entry point : managed port vs native reference.
//   dotnet run -c Release --project LZ4.Managed.Benchmarks -- --filter *            (all benchmarks)
//   dotnet run -c Release --project LZ4.Managed.Benchmarks -- --filter *CompressHC* (one class)
//   ... --job short                                                                (quicker, less precise)
// Without arguments, an interactive menu lists the benchmark classes.

var config = DefaultConfig.Instance
    .AddColumn(new ThroughputColumn())
    .AddDiagnoser(MemoryDiagnoser.Default)
    .AddExporter(MarkdownExporter.GitHub)
    .WithSummaryStyle(SummaryStyle.Default.WithRatioStyle(RatioStyle.Percentage))
    .WithOrderer(new BenchmarkDotNet.Order.DefaultOrderer(BenchmarkDotNet.Order.SummaryOrderPolicy.Declared))
    // ManagedCompressions.Lz4 only where its output is that of native lz4 : CompressHC at level 9 (see CompressHC)
    .AddFilter(new BenchmarkDotNet.Filters.SimpleFilter(b =>
        b.Descriptor.WorkloadMethod.Name != "ManagedCompressions"
        || b.Descriptor.Type != typeof(CompressHC)
        || (b.Parameters["Level"] is int level && level == CompressHC.ManagedCompressionsLevel)));

BenchmarkSwitcher.FromAssembly(typeof(CodecBenchmarkBase).Assembly).Run(args, config);

/// <summary>Throughput in MB/s (10^6 bytes) of uncompressed data, from the mean time of the operation.</summary>
internal sealed class ThroughputColumn : IColumn
{
    public string Id => nameof(ThroughputColumn);
    public string ColumnName => "MB/s";
    public bool AlwaysShow => true;
    public ColumnCategory Category => ColumnCategory.Custom;
    public int PriorityInCategory => 0;
    public bool IsNumeric => true;
    public UnitType UnitType => UnitType.Dimensionless;
    public string Legend => "Throughput on uncompressed data (1 MB = 10^6 bytes)";
    public bool IsAvailable(Summary summary) => true;
    public bool IsDefault(Summary summary, BenchmarkDotNet.Running.BenchmarkCase benchmarkCase) => false;
    public string GetValue(Summary summary, BenchmarkDotNet.Running.BenchmarkCase benchmarkCase) =>
        GetValue(summary, benchmarkCase, SummaryStyle.Default);

    public string GetValue(Summary summary, BenchmarkDotNet.Running.BenchmarkCase benchmarkCase, SummaryStyle style)
    {
        double? meanNs = summary[benchmarkCase]?.ResultStatistics?.Mean;
        if (meanNs is not > 0)
        {
            return "-";
        }

        // an instance with the parameters of the case reports its processed size
        Type type = benchmarkCase.Descriptor.Type;
        if (Activator.CreateInstance(type) is not IThroughputBenchmark instance)
        {
            return "-";
        }

        foreach (var parameter in benchmarkCase.Parameters.Items)
        {
            type.GetProperty(parameter.Name)?.SetValue(instance, parameter.Value);
        }

        return (instance.ProcessedBytes / meanNs.Value * 1e3).ToString("F1");   // bytes/ns * 1e9 / 1e6
    }
}
