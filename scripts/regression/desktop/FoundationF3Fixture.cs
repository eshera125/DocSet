using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using DocSet.Application.AI;
using DocSet.Infrastructure.Recognition;
using DocSet.Infrastructure.Workspace;

namespace DocSet.Desktop.Acceptance;

internal static class FoundationF3Fixture
{
    internal static int Run(string root)
    {
        string posts = Path.Combine(root, "fixture-posts.txt");
        string requests = Path.Combine(root, "fixture-requests.jsonl");
        string crash = Path.Combine(root, "crash-in-save");
        string pauseResponse = Path.Combine(root, "pause-response");
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DOCSET_AI_PROFILE_DIR")))
            Environment.SetEnvironmentVariable("DOCSET_AI_PROFILE_DIR", Path.Combine(root, "offline-ai"));
        var app = new App
        {
            RecognitionTransportFactory = (profiles, capture) =>
            {
                var snapshot = profiles.Snapshot;
                return profiles.Ai.CreateProviderManagedTransport(snapshot, AiPurpose.MaterialRecognition,
                    new OfflineProvider(posts, requests, pauseResponse), capture: capture);
            },
            WorkspaceFactory = workspace => new FileSystemObjectWorkspace(workspace, stage =>
            {
                if (stage != "save:LibrarySaved" || !File.Exists(posts) || !File.Exists(crash)) return;
                File.WriteAllText(crash + ".reached", stage);
                Thread.Sleep(Timeout.Infinite);
            })
        };
        app.InitializeComponent();
        // WPF reads the process command line; the production parser recognizes --workspace.
        return app.Run();
    }

    private sealed class OfflineProvider(string posts, string requests, string pauseResponse) : HttpMessageHandler
    {
        private readonly object _log = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.Method != HttpMethod.Post) throw new InvalidOperationException("The fixture only serves inference.");
            string body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(token);
            string description = Describe(body, out int page);
            lock (_log)
            {
                File.AppendAllText(posts, "POST" + Environment.NewLine);
                File.AppendAllText(requests, description + Environment.NewLine);
            }
            while (File.Exists(pauseResponse)) await Task.Delay(60, token);
            return new(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new
                {
                    id = "gen-fixture-01",
                    choices = new[]
                    {
                        new { finish_reason = "stop", message = new { content = """
                            {"type":"passport","type_source":{"page":1,"quote":"Product passport"},
                             "number":{"page":1,"quote":"Document number: UCH-42","value":"UCH-42","meaning":"document"},
                             "date":{"page":1,"quote":"Date of issue: 05.04.2026","value":"2026-04-05","meaning":"issue"},
                             "valid_from":null,"expiration":null,"ambiguous":false}
                            """.Replace("\"page\":1", $"\"page\":{page}", StringComparison.Ordinal) } }
                    },
                    usage = new { cost = .01m }
                })
            };
        }

        private static string Describe(string body, out int page)
        {
            page = 1;
            try
            {
                using var document = JsonDocument.Parse(body);
                var root = document.RootElement;
                string model = root.TryGetProperty("model", out var modelElement) && modelElement.ValueKind == JsonValueKind.String
                    ? modelElement.GetString() ?? "" : "";
                var labels = new List<string>();
                int images = 0;
                if (root.TryGetProperty("messages", out var messages) && messages.ValueKind == JsonValueKind.Array)
                {
                    foreach (var message in messages.EnumerateArray())
                    {
                        if (!message.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array) continue;
                        foreach (var part in content.EnumerateArray())
                        {
                            if (!part.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String) continue;
                            if (type.GetString() == "text" && part.TryGetProperty("text", out var text) &&
                                text.GetString() is { } label && label.StartsWith("Страница оригинала ", StringComparison.Ordinal))
                                labels.Add(label.Split('.')[0] + ".");
                            else if (type.GetString() == "image_url") images++;
                        }
                    }
                }
                if (labels is ["Страница оригинала 2."]) page = 2;
                return JsonSerializer.Serialize(new { model, images, labels });
            }
            catch (JsonException)
            {
                return JsonSerializer.Serialize(new { model = "", images = 0, labels = Array.Empty<string>() });
            }
        }
    }
}
