using System.IO;
using System.Text.Json.Nodes;
using DocSet.Application.Recognition;
using DocSet.Desktop.Recognition;
using DocSet.Infrastructure.Recognition;

namespace DocSet.Desktop.Tests;

public sealed class CloudProfileTests
{
    [Fact]
    public void Dpapi_round_trip_is_bound_to_profile_endpoint_and_removal()
    {
        const string secret = "secret-for-dpapi-test";
        string folder = Path.Combine(Path.GetTempPath(), "DocSet-AiSettings-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new CloudProfileStore(folder);
            var profile = new CloudProfile(Guid.NewGuid(), "Личный", CloudProviderKind.OpenAiCompatible, CloudEndpoints.OpenAi, "vision");
            var settings = new CloudSettings(true, profile.Id, Profiles: [profile]);
            store.Save(settings, new Dictionary<Guid, string?> { [profile.Id] = secret });
            string path = Path.Combine(folder, "profiles.json");
            string saved = File.ReadAllText(path);
            Assert.DoesNotContain(secret, saved);
            var previousFile = JsonNode.Parse(saved)!;
            previousFile["Settings"]!["Profiles"]![0]!["UseSystemProxy"] = false;
            File.WriteAllText(path, previousFile.ToJsonString());
            Assert.Equal(profile, Assert.Single(store.ReadSettings().Profiles!));
            Assert.Equal(secret, new CloudProfileStore(folder).Read(profile));
            Assert.Equal(secret, store.Read(profile with { Model = "another-vision-model" }));
            var moved = profile with { Endpoint = "https://custom.example.org/v1" };
            Assert.Null(store.Read(moved));
            store.Save(settings with { Profiles = [moved] }, new Dictionary<Guid, string?>());
            Assert.False(store.HasKey(profile.Id));
            Assert.Null(store.Read(moved));
            store.Save(settings with { Profiles = [moved] }, new Dictionary<Guid, string?> { [profile.Id] = secret });
            Assert.Equal(secret, store.Read(moved));
            store.Save(new CloudSettings(), new Dictionary<Guid, string?>());
            Assert.Empty(store.ReadSettings().Profiles ?? []);
            Assert.False(store.HasKey(profile.Id));
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
    }
}
