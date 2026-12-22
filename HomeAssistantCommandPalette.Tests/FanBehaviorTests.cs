using System.Collections.Generic;
using System.Linq;
using HomeAssistantCommandPalette.Pages.Domains;
using HomeAssistantCommandPalette.Pages.Domains.Behaviors;
using HomeAssistantCommandPalette.Services;
using HomeAssistantCommandPalette.Tests.Fakes;
using Microsoft.CommandPalette.Extensions;
using Microsoft.CommandPalette.Extensions.Toolkit;

namespace HomeAssistantCommandPalette.Tests;

public class FanBehaviorTests
{
    private static (DomainCtx ctx, RecordingHaClient client) MakeCtx(
        string state = "on",
        IReadOnlyDictionary<string, object?>? attrs = null)
    {
        var entity = TestEntities.Make("fan.bedroom", state, friendlyName: "Bedroom", attributes: attrs);
        var client = new RecordingHaClient();
        var ctx = new DomainCtx(entity, client, new HaSettings(), OnSuccess: () => { });
        return (ctx, client);
    }

    [Fact]
    public void Primary_calls_toggle()
    {
        var (ctx, client) = MakeCtx();
        ((InvokableCommand)new FanBehavior().BuildPrimary(in ctx)).Invoke();
        Assert.Equal(("fan", "toggle"), (client.Calls[0].Domain, client.Calls[0].Service));
    }

    [Fact]
    public void Set_speed_off_omits_speed_actions_and_submenu()
    {
        var (ctx, _) = MakeCtx(attrs: new Dictionary<string, object?>
        {
            ["supported_features"] = 0L,  // explicit zero — SET_SPEED off
        });
        var items = new List<IContextItem>();
        new FanBehavior().AddContextItems(in ctx, items);
        // Just turn_on / turn_off.
        Assert.Equal(2, items.Count);
    }

    [Fact]
    public void Set_speed_supported_emits_presets_submenu()
    {
        var (ctx, _) = MakeCtx(attrs: new Dictionary<string, object?>
        {
            ["supported_features"] = 1L,  // SET_SPEED
        });
        var items = new List<IContextItem>();
        new FanBehavior().AddContextItems(in ctx, items);
        // turn_on, turn_off, presets submenu.
        Assert.Equal(3, items.Count);
        var sub = (CommandContextItem)items[2];
        Assert.Equal("Set speed…", sub.Title);
        Assert.Equal(4, sub.MoreCommands!.Length);
    }

    [Fact]
    public void Speed_up_and_down_emitted_when_step_present()
    {
        var (ctx, client) = MakeCtx(attrs: new Dictionary<string, object?>
        {
            ["supported_features"] = 1L,
            ["percentage"] = 50L,
            ["percentage_step"] = 25L,
        });
        var items = new List<IContextItem>();
        new FanBehavior().AddContextItems(in ctx, items);
        // turn_on, turn_off, speed up, speed down, presets submenu = 5.
        Assert.Equal(5, items.Count);
        ((InvokableCommand)((CommandContextItem)items[2]).Command!).Invoke();
        Assert.Equal(75, client.Calls[0].ExtraData!["percentage"]);
    }

    [Fact]
    public void Speed_up_clamped_at_100()
    {
        var (ctx, _) = MakeCtx(attrs: new Dictionary<string, object?>
        {
            ["supported_features"] = 1L,
            ["percentage"] = 90L,
            ["percentage_step"] = 25L,  // 90 + 25 = 115 → drop the up action
        });
        var items = new List<IContextItem>();
        new FanBehavior().AddContextItems(in ctx, items);
        // turn_on, turn_off, speed down, presets — no speed-up.
        var hasSpeedUp = items
            .OfType<CommandContextItem>()
            .Any(i => i.Command?.Name?.StartsWith("Speed up", System.StringComparison.Ordinal) == true);
        Assert.False(hasSpeedUp);
    }

    private static List<CommandContextItem> BuildItems(in DomainCtx ctx)
    {
        var items = new List<IContextItem>();
        new FanBehavior().AddContextItems(in ctx, items);
        return items.Cast<CommandContextItem>().ToList();
    }

    private static List<CommandContextItem> SpeedMenu(in DomainCtx ctx)
        => BuildItems(in ctx).Single(i => i.Title == "Set speed…")
            .MoreCommands!.Cast<CommandContextItem>().ToList();

    [Fact]
    public void Six_speed_fan_lists_each_level_with_floored_percentage()
    {
        var (ctx, client) = MakeCtx(attrs: new Dictionary<string, object?>
        {
            ["supported_features"] = 49L,
            ["percentage_step"] = 16.666666666666668,
        });

        var menu = SpeedMenu(in ctx);

        Assert.Equal(
            new[] { "Speed 1 (16%)", "Speed 2 (33%)", "Speed 3 (50%)", "Speed 4 (66%)", "Speed 5 (83%)", "Speed 6 (100%)" },
            menu.Select(i => i.Command!.Name));

        foreach (var item in menu) ((InvokableCommand)item.Command!).Invoke();
        Assert.All(client.Calls, c => Assert.Equal(("fan", "turn_on"), (c.Domain, c.Service)));
        Assert.Equal(new object?[] { 16, 33, 50, 66, 83, 100 }, client.Calls.Select(c => c.ExtraData!["percentage"]));
    }

    [Theory]
    [InlineData(100.0, 1)]
    [InlineData(33.333333333333336, 3)]
    [InlineData(10.0, 10)]
    public void Fans_with_up_to_ten_speeds_list_every_level(double step, int expected)
    {
        var (ctx, _) = MakeCtx(attrs: new Dictionary<string, object?> { ["percentage_step"] = step });
        var menu = SpeedMenu(in ctx);
        Assert.Equal(expected, menu.Count);
        Assert.Equal($"Speed {expected} (100%)", menu[^1].Command!.Name);
    }

    [Theory]
    [InlineData(100.0 / 11)]
    [InlineData(1.0)]
    [InlineData(0.001)]
    public void Fine_grained_fan_offers_presets_and_custom_percentage(double step)
    {
        var (ctx, _) = MakeCtx(attrs: new Dictionary<string, object?> { ["percentage_step"] = step });
        var menu = SpeedMenu(in ctx);
        Assert.Equal(
            new[] { "25%", "50%", "75%", "100%", "Custom percentage…" },
            menu.Select(i => i.Command!.Name));
        Assert.IsAssignableFrom<IContentPage>(menu[^1].Command);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("abc")]
    [InlineData(0L)]
    [InlineData(-5.0)]
    [InlineData(150.0)]
    [InlineData(double.NaN)]
    public void Invalid_step_falls_back_to_presets_without_speed_up_or_down(object? step)
    {
        var (ctx, _) = MakeCtx(attrs: new Dictionary<string, object?>
        {
            ["supported_features"] = 1L,
            ["percentage"] = 50L,
            ["percentage_step"] = step,
        });
        Assert.Equal(3, BuildItems(in ctx).Count);
        Assert.Equal(new[] { "25%", "50%", "75%", "100%" }, SpeedMenu(in ctx).Select(i => i.Command!.Name));
    }

    [Theory]
    [InlineData(0L, "Speed up to 16%", null)]
    [InlineData(16L, "Speed up to 33%", "Speed down to 0%")]
    [InlineData(17L, "Speed up to 33%", "Speed down to 0%")]
    [InlineData(50L, "Speed up to 66%", "Speed down to 33%")]
    [InlineData(66L, "Speed up to 83%", "Speed down to 50%")]
    [InlineData(100L, null, "Speed down to 83%")]
    public void Six_speed_fan_steps_one_level_at_a_time(long percentage, string? up, string? down)
    {
        var (ctx, _) = MakeCtx(attrs: new Dictionary<string, object?>
        {
            ["percentage"] = percentage,
            ["percentage_step"] = 16.666666666666668,
        });
        var names = BuildItems(in ctx).Select(i => i.Command?.Name ?? string.Empty).ToList();
        Assert.Equal(up, names.SingleOrDefault(n => n.StartsWith("Speed up", System.StringComparison.Ordinal)));
        Assert.Equal(down, names.SingleOrDefault(n => n.StartsWith("Speed down", System.StringComparison.Ordinal)));
    }
}
