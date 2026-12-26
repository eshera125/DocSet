using System.Text;
using DocSet.Application.Objects;
using DocSet.Domain.People;

namespace DocSet.Application.Tests;

public sealed class SnapshotJsonTests
{
    [Fact]
    public void Stream_snapshot_has_the_same_UTF8_bytes_as_the_existing_string_format()
    {
        var snapshot = new Fixture("Объект / паспорт", new HashSet<SignatoryRole>
        {
            SignatoryRole.CustomerSupervisor, SignatoryRole.GeneralContractor,
        });
        using var buffer = new MemoryStream();

        SnapshotJson.Write(buffer, snapshot);

        var expected = Encoding.UTF8.GetBytes(SnapshotJson.Write(snapshot));
        Assert.Equal(expected, buffer.ToArray());
        var restored = SnapshotJson.Read<Fixture>(Encoding.UTF8.GetString(buffer.ToArray()));
        Assert.Equal(snapshot.Name, restored.Name);
        Assert.True(restored.Roles.SetEquals(snapshot.Roles));
    }

    private sealed record Fixture(string Name, IReadOnlySet<SignatoryRole> Roles);
}
