using Custodia.Domain.Assets;
using Custodia.Domain.Common;
using Xunit;

namespace Custodia.UnitTests;

public sealed class AssetTests
{
    private static readonly Guid Org = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 1, 0, 0, TimeSpan.Zero);

    private static Asset NewAsset(string tag = "LT-001") =>
        new(Org, tag, "Laptop", Guid.CreateVersion7(), Guid.CreateVersion7(), Now);

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Tag_and_name_are_required(string blank)
    {
        Assert.Throws<DomainException>(() => NewAsset(blank));
        Assert.Throws<DomainException>(() => NewAsset().Rename(blank));
    }

    [Fact]
    public void Tag_is_trimmed_and_compared_without_case()
    {
        var asset = NewAsset("  lt-001 ");
        Assert.Equal("lt-001", asset.Tag);
        Assert.Equal("LT-001", asset.NormalisedTag);
    }

    [Fact]
    public void Changing_status_records_previous_and_new_status()
    {
        var asset = NewAsset();
        var before = asset.StatusId;
        var next = Guid.CreateVersion7();
        var actor = Guid.CreateVersion7();

        asset.ChangeStatus(next, actor, "Sent for repair", Now);

        var entry = Assert.Single(asset.StatusHistory);
        Assert.Equal((before, next, actor, "Sent for repair"), (entry.FromStatusId, entry.ToStatusId, entry.ActorId, entry.Reason));
    }

    [Fact]
    public void Setting_the_same_status_records_nothing()
    {
        var asset = NewAsset();
        asset.ChangeStatus(asset.StatusId, Guid.CreateVersion7(), null, Now);
        Assert.Empty(asset.StatusHistory);
    }

    [Fact]
    public void Price_needs_a_currency_and_cannot_be_negative()
    {
        Assert.Throws<DomainException>(() => NewAsset().SetPurchase(null, 10m, null, null));
        Assert.Throws<DomainException>(() => NewAsset().SetPurchase(null, -1m, "AUD", null));
        Assert.Throws<DomainException>(() => NewAsset().SetPurchase(null, 1m, "dollars", null));
        var asset = NewAsset();
        asset.SetPurchase(new DateOnly(2026, 1, 2), 10.5m, "aud", null);
        Assert.Equal("AUD", asset.Currency);
    }

    [Fact]
    public void Parent_cannot_be_itself_or_a_descendant()
    {
        Guid a = Guid.CreateVersion7(), b = Guid.CreateVersion7(), c = Guid.CreateVersion7();
        // c is inside b, b is inside a.
        var parents = new Dictionary<Guid, Guid?> { [a] = null, [b] = a, [c] = b };
        Assert.True(Hierarchy.WouldCreateCycle(a, a, id => parents[id]));
        Assert.True(Hierarchy.WouldCreateCycle(a, c, id => parents[id]));
        Assert.False(Hierarchy.WouldCreateCycle(c, a, id => parents[id]));
        Assert.False(Hierarchy.WouldCreateCycle(a, null, id => parents[id]));
    }

    [Fact]
    public void Default_statuses_match_the_agreed_list()
    {
        Assert.Equal(
            ["Ordered", "Received", "Available", "Reserved", "Assigned", "On loan", "In transit", "Under maintenance",
             "Under repair", "Damaged", "Missing", "Stolen", "Retired", "Disposed", "Sold"],
            DefaultStatuses.All.Select(s => s.Name));
    }
}
