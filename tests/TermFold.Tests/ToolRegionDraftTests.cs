using TermFold.Data;
using TermFold.Desktop;

namespace TermFold.Tests;

public sealed class ToolRegionDraftTests
{
    [Fact]
    public void Saving_without_edits_writes_neither_existing_nor_discovered_tools()
    {
        var tools = new[]
        {
            new ToolProfile { Name = "Claude", Executable = "claude" },
            new ToolProfile { Name = "SSH", Host = "server.invalid", Port = 2222, AllowedRegions = [" us ", "US"] },
            new ToolProfile { Name = "Custom", RegionCheckEnabled = false, AllowedRegions = [] }
        };
        foreach (var tool in tools)
        {
            var draft = new MainWindow.ToolRegionDraft(tool, false);
            Assert.Null(draft.GetUpdate());
        }
        Assert.Null(new MainWindow.ToolRegionDraft(tools[0], true).GetUpdate());
    }

    [Fact]
    public void Changing_just_the_toggle_keeps_inherited_regions()
    {
        var draft = new MainWindow.ToolRegionDraft(new ToolProfile { Name = "Claude" }, true);
        draft.Enabled = !draft.Enabled;
        var updated = Assert.IsType<ToolProfile>(draft.GetUpdate());
        Assert.Equal(draft.Enabled, updated.RegionCheckEnabled);
        Assert.Null(updated.AllowedRegions);
    }

    [Fact]
    public void Editing_regions_preserves_every_other_tool_property()
    {
        var tool = new ToolProfile();
        var properties = typeof(ToolProfile).GetProperties();
        foreach (var property in properties)
        {
            // Give every property a non-default value so a newly omitted field cannot pass by accident.
            object value = property.PropertyType switch
            {
                var t when t == typeof(string) => "test-" + property.Name,
                var t when t == typeof(int) => 2222,
                var t when t == typeof(bool?) => false,
                var t when t == typeof(List<string>) => new List<string> { "US" },
                var t when t == typeof(Dictionary<string, string>) => new Dictionary<string, string> { ["TEST"] = "value" },
                _ => throw new InvalidOperationException($"Add test data for {property.Name}")
            };
            property.SetValue(tool, value);
        }
        var draft = new MainWindow.ToolRegionDraft(tool, false) { Enabled = true };
        draft.AllowedRegions.AddRange([" jp ", "JP"]);
        var updated = Assert.IsType<ToolProfile>(draft.GetUpdate());
        Assert.NotSame(tool, updated);
        Assert.True(updated.RegionCheckEnabled);
        Assert.Equal(["US", "JP"], updated.AllowedRegions);
        Assert.False(tool.RegionCheckEnabled);
        Assert.Equal(["US"], tool.AllowedRegions);
        foreach (var property in properties)
        {
            if (property.Name is not (nameof(ToolProfile.RegionCheckEnabled) or nameof(ToolProfile.AllowedRegions)))
            {
                Assert.Equal(property.GetValue(tool), property.GetValue(updated));
            }
        }
    }
}
