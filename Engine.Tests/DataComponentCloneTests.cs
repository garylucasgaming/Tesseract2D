using Engine.Core.ECS.Components;
using System.Collections.Generic;
using Xunit;

namespace Engine.Tests;

// DataComponent.Clone deep copy (BF14 consistency): row-level clones go
// through the ComponentSerializer round-trip, so mutable collection members
// are independent copies rather than references shared with the original.
// Identity (AssetID) and reference links (DatabaseReference / DataReference)
// are carried over on purpose — they are identity, not owned state.
public class DataComponentCloneTests
{
    private sealed class ProbeRow : DataComponent
    {
        public override string DisplayName { get; set; } = "Probe";
        public List<string> Values { get; set; } = new();
    }

    [Fact]
    public void CloneDeepCopiesMutableCollectionMembers()
    {
        var original = new ProbeRow();
        original.Values.Add("a");

        var clone = (ProbeRow)original.Clone();

        Assert.NotSame(original.Values, clone.Values);
        Assert.Equal(original.Values, clone.Values);

        original.Values.Add("b");
        Assert.DoesNotContain("b", clone.Values);
    }

    [Fact]
    public void ClonePreservesRowIdentityAndScalarState()
    {
        var original = new ProbeRow { DisplayName = "Row" };
        var assetId = original.AssetID;
        original.Values.Add("keep");

        var clone = (ProbeRow)original.Clone();

        Assert.Equal(assetId, clone.AssetID);
        Assert.Equal("Row", clone.DisplayName);
        Assert.Equal("keep", Assert.Single(clone.Values));
    }

    [Fact]
    public void TileDataComponentCloneStillDetachesTagsAndGameEvent()
    {
        var row = new TileDataComponent
        {
            DisplayName = "Tile",
            TileSize = 32,
            TileType = TileType.Grass,
            hasCollider = true,
            SpritePath = "tiles/grass"
        };
        row.Tags.Add("solid");

        var clone = (TileDataComponent)row.Clone();

        Assert.NotSame(row.Tags, clone.Tags);
        Assert.Equal(row.Tags, clone.Tags);
        row.Tags.Add("extra");
        Assert.DoesNotContain("extra", clone.Tags);

        Assert.Equal(32, clone.TileSize);
        Assert.Equal(TileType.Grass, clone.TileType);
        Assert.True(clone.hasCollider);
        Assert.Equal("tiles/grass", clone.SpritePath);
        Assert.NotSame(row.TileEvent, clone.TileEvent);
    }
}
