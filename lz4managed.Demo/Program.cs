using System.Globalization;
using System.Net;
using System.Text.Json;
using LZ4Managed;
using LZ4Managed.Internal;
using MessagePack;

const int trainingCount = 100;
const int evaluationCount = 1_000;

if (args is ["--help" or "-h"])
{
    PrintUsage(Console.Out);
    return 0;
}

int seed = Random.Shared.Next();
if (args.Length > 1 || (args.Length == 1 && !int.TryParse(args[0], CultureInfo.InvariantCulture, out seed)))
{
    PrintUsage(Console.Error);
    return 2;
}

var random = new Random(seed);
int since = random.Next(100_000_000, 900_000_000);
Console.WriteLine($"Downloading {trainingCount + evaluationCount:N0} public GitHub repositories after ID {since} (seed {seed}).");

try
{
    Repository[] repositories = await DownloadRepositoriesAsync(since, trainingCount + evaluationCount);
    random.Shuffle(repositories);

    var samples = new ReadOnlyMemory<byte>[trainingCount];
    for (int i = 0; i < samples.Length; i++)
    {
        samples[i] = repositories[i].MessagePack;
    }

    LZ4Dictionary dictionary = FastCover.Train(samples, LZ4Dictionary.MaxSize);
    if (dictionary.Content.IsEmpty)
    {
        throw new InvalidDataException("FastCover produced an empty dictionary.");
    }

    var frameOptions = new LZ4FrameOptions { ContentSize = true };
    var dictionaryOptions = frameOptions with { Dictionary = dictionary, DictionaryId = 1 };
    long jsonBytes = 0;
    long messagePackBytes = 0;
    long lz4Bytes = 0;
    long dictionaryLz4Bytes = 0;

    foreach (Repository repository in repositories.AsSpan(trainingCount))
    {
        byte[] packed = repository.MessagePack;
        byte[] frame = LZ4Frame.Compress(packed, dictionaryOptions);
        if (!LZ4Frame.Decompress(frame, dictionary).AsSpan().SequenceEqual(packed))
        {
            throw new InvalidDataException($"LZ4 round trip failed for repository {repository.Id}.");
        }

        jsonBytes += repository.JsonLength;
        messagePackBytes += packed.Length;
        lz4Bytes += LZ4Frame.Compress(packed, frameOptions).Length;
        dictionaryLz4Bytes += frame.Length;
    }

    Console.WriteLine($"Trained a {dictionary.Content.Length:N0}-byte dictionary on {trainingCount:N0} repositories.");
    Console.WriteLine($"Verified dictionary-compressed round trips for all {evaluationCount:N0} held-out repositories.");
    Console.WriteLine();
    Console.WriteLine($"{"Representation",-37} {"Total bytes",13} {"Bytes/item",12} {"% of JSON",11}");
    PrintSize("GitHub JSON", jsonBytes, jsonBytes, evaluationCount);
    PrintSize("MessagePack", messagePackBytes, jsonBytes, evaluationCount);
    PrintSize("MessagePack + LZ4", lz4Bytes, jsonBytes, evaluationCount);
    PrintSize("MessagePack + LZ4 with dictionary", dictionaryLz4Bytes, jsonBytes, evaluationCount);
    PrintSize("Including the dictionary once", dictionaryLz4Bytes + dictionary.Content.Length, jsonBytes, evaluationCount);
    return 0;
}
catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException or InvalidDataException)
{
    Console.Error.WriteLine(exception.Message);
    return 1;
}

static void PrintUsage(TextWriter output) =>
    output.WriteLine("Usage: dotnet run --project lz4managed.Demo -c Release -- [seed]");

static void PrintSize(string label, long bytes, long jsonBytes, int count) =>
    Console.WriteLine($"{label,-37} {bytes,13:N0} {(double)bytes / count,12:N1} {(double)bytes / jsonBytes,11:P2}");

static async Task<Repository[]> DownloadRepositoriesAsync(int since, int count)
{
    using var client = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All })
    {
        Timeout = TimeSpan.FromSeconds(30),
    };
    client.DefaultRequestHeaders.UserAgent.ParseAdd("lz4managed-demo/1.0");
    client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    client.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");

    var repositories = new List<Repository>(count);
    var seenIds = new HashSet<long>();
    var visitedPages = new HashSet<Uri>();
    Uri? nextPage = new($"https://api.github.com/repositories?since={since}&per_page=100");
    while (nextPage is not null && visitedPages.Add(nextPage))
    {
        using HttpResponseMessage response = await client.GetAsync(nextPage);
        response.EnsureSuccessStatusCode();
        byte[] json = await response.Content.ReadAsByteArrayAsync();
        AddRepositories(json, repositories, seenIds, count);
        if (repositories.Count == count)
        {
            return repositories.ToArray();
        }

        nextPage = GetNextPage(response);
    }

    throw new InvalidDataException($"GitHub pagination returned only {repositories.Count:N0} of {count:N0} unique repositories.");
}

static void AddRepositories(ReadOnlySpan<byte> json, List<Repository> repositories, HashSet<long> seenIds, int count)
{
    var reader = new Utf8JsonReader(json);
    if (!reader.Read() || reader.TokenType != JsonTokenType.StartArray)
    {
        throw new JsonException("GitHub did not return an array of repositories.");
    }

    while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
    {
        int start = (int)reader.TokenStartIndex;
        using JsonDocument item = JsonDocument.ParseValue(ref reader);
        long id = item.RootElement.GetProperty("id").GetInt64();
        if (seenIds.Add(id))
        {
            ReadOnlySpan<byte> originalJson = json[start..(int)reader.BytesConsumed];
            repositories.Add(new Repository(id, originalJson.Length, MessagePackSerializer.ConvertFromJson(originalJson)));
            if (repositories.Count == count)
            {
                return;
            }
        }
    }
}

static Uri? GetNextPage(HttpResponseMessage response)
{
    const string nextRelation = ">; rel=\"next\"";
    if (response.Headers.TryGetValues("Link", out IEnumerable<string>? headers))
    {
        foreach (string header in headers)
        {
            foreach (string link in header.Split(',', StringSplitOptions.TrimEntries))
            {
                if (link.StartsWith('<') && link.EndsWith(nextRelation, StringComparison.Ordinal) &&
                    Uri.TryCreate(link[1..^nextRelation.Length], UriKind.Absolute, out Uri? uri) &&
                    uri.Scheme == Uri.UriSchemeHttps && uri.Host == "api.github.com")
                {
                    return uri;
                }
            }
        }
    }

    return null;
}

file sealed record Repository(long Id, int JsonLength, byte[] MessagePack);
