using DocSet.Application.Commands;
using DocSet.Application.Objects;
using DocSet.Domain.Acts;
using DocSet.Domain.Objects;

namespace DocSet.Application.Tests;

public sealed class ActNumberPolicyTests
{
    [Fact]
    public void Working_set_uses_the_same_ordered_conflicts_as_single_act_checks()
    {
        Guid objectId = Guid.NewGuid();
        var catalog = new ObjectCatalog(new() { Id = objectId }, [], [], [], [], [], [], [], []);
        var current = new Act { ObjectId = objectId, NumberBase = 42 };
        var cancelled = new Act { ObjectId = objectId, NumberBase = 42, Status = ActStatus.Cancelled };
        var laterDuplicate = new Act { ObjectId = objectId, NumberBase = 42 };
        var unnumbered = new Act { ObjectId = objectId };
        var differentType = new Act { ObjectId = objectId, NumberBase = 42, ActType = "АООК" };
        Act[] working = [current, cancelled, laterDuplicate, unnumbered, differentType];
        var key = ActNumbering.ComparisonKey(current, catalog.Site.Settings.NumberMask)!;
        var snapshot = new ConstructionNumberSnapshot(Guid.NewGuid(),
            [
                new(objectId, "Текущий", Guid.NewGuid(), key.ActType, "42", key.NormalizedNumber, ActStatus.Ready, false),
                new(Guid.NewGuid(), "Другой", current.Id, key.ActType, "42", key.NormalizedNumber, ActStatus.Ready, true),
                new(Guid.NewGuid(), "Следующий", Guid.NewGuid(), key.ActType, "42", key.NormalizedNumber, ActStatus.Ready, false),
            ],
            [new(Guid.NewGuid(), "Внешний", "Недоступен")]);

        var expected = working.SelectMany(act => ActNumberPolicy.CheckAct(act, catalog, working, [], snapshot, false)).ToArray();
        var indexed = ActNumberPolicy.CheckWorkingSet(catalog, working, [], snapshot).SelectMany(result => result.Issues).ToArray();

        Assert.Equal(expected, indexed);
        Assert.Equal(new[]
        {
            ActNumberPolicy.CancelledConflictCode, ActNumberPolicy.HistoricalConflictCode, ActNumberPolicy.VerificationIncompleteCode,
        }, indexed.Where(diagnostic => diagnostic.EntityId == current.Id).Select(diagnostic => diagnostic.Code));
        Assert.DoesNotContain(indexed, diagnostic => diagnostic.EntityId == unnumbered.Id);
        Assert.Single(indexed, diagnostic => diagnostic.EntityId == differentType.Id);
    }
}
