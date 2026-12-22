using System;
using System.Collections.Generic;
using HomeAssistantCommandPalette.Commands;
using HomeAssistantCommandPalette.Models;
using HomeAssistantCommandPalette.Pages.Forms;
using HomeAssistantCommandPalette.Services;
using Microsoft.CommandPalette.Extensions;
using Microsoft.CommandPalette.Extensions.Toolkit;

namespace HomeAssistantCommandPalette.Pages.Domains.Behaviors;

public sealed class FanBehavior : DomainBehavior
{
    // HA FanEntityFeature: bit 1 SET_SPEED. Higher bits (oscillation,
    // direction, presets) aren't gated on context items here — direction
    // and oscillation are read-only rows; preset_mode is read-only too.
    private const long SetSpeed = 1;

    private const int MaxListedSpeeds = 10;

    public override string Domain => "fan";

    public override ICommand BuildPrimary(in DomainCtx ctx)
        => new CallServiceCommand(
            ctx.Client, "fan", "toggle", ctx.Entity.EntityId,
            $"Toggle {ctx.Entity.FriendlyName}",
            icon: Icons.Toggle, onSuccess: ctx.OnSuccess);

    public override void AddContextItems(in DomainCtx ctx, List<IContextItem> items)
    {
        var entity = ctx.Entity;
        var name = entity.FriendlyName;

        items.Add(new CommandContextItem(new CallServiceCommand(
            ctx.Client, "fan", "turn_on", entity.EntityId,
            $"Turn on {name}", icon: Icons.TurnOn, onSuccess: ctx.OnSuccess)));
        items.Add(new CommandContextItem(new CallServiceCommand(
            ctx.Client, "fan", "turn_off", entity.EntityId,
            $"Turn off {name}", icon: Icons.TurnOff, onSuccess: ctx.OnSuccess)));

        var sf = entity.Attributes.TryGetValue("supported_features", out var sfo) && sfo is long b ? b : -1;
        var supportsSpeed = sf < 0 || (sf & SetSpeed) == SetSpeed;
        if (!supportsSpeed) return;

        var speedCount = SpeedCount(entity);

        // Speed up / down — one level from the current one. Skip when the
        // device doesn't publish a usable percentage_step, or when the
        // resulting level would be out of range.
        if (speedCount > 0 && DomainHelpers.TryGetDouble(entity.Attributes, "percentage", out var currentPct))
        {
            var level = (int)Math.Round(currentPct * speedCount / 100);
            if (level < speedCount)
            {
                var up = LevelToPercentage(level + 1, speedCount);
                items.Add(new CommandContextItem(new CallServiceCommand(
                    ctx.Client, "fan", "turn_on", entity.EntityId,
                    $"Speed up to {up}%", icon: Icons.Fan,
                    extraData: new Dictionary<string, object?> { ["percentage"] = up },
                    onSuccess: ctx.OnSuccess)));
            }
            if (level > 0)
            {
                var down = LevelToPercentage(level - 1, speedCount);
                items.Add(new CommandContextItem(new CallServiceCommand(
                    ctx.Client, "fan", "turn_on", entity.EntityId,
                    $"Speed down to {down}%", icon: Icons.Fan,
                    extraData: new Dictionary<string, object?> { ["percentage"] = down },
                    onSuccess: ctx.OnSuccess)));
            }
        }

        // 0% is intentionally omitted because Turn off already exists above.
        items.Add(new CommandContextItem(new NoOpCommand())
        {
            Title = "Set speed…",
            Icon = Icons.Fan,
            MoreCommands = BuildSpeedItems(in ctx, speedCount),
        });
    }

    private static IContextItem[] BuildSpeedItems(in DomainCtx ctx, int speedCount)
    {
        var client = ctx.Client;
        var onSuccess = ctx.OnSuccess;
        var entity = ctx.Entity;
        var speeds = new List<IContextItem>();

        if (speedCount is > 0 and <= MaxListedSpeeds)
        {
            for (var level = 1; level <= speedCount; level++)
            {
                var pct = LevelToPercentage(level, speedCount);
                speeds.Add(SpeedPreset(client, entity.EntityId, onSuccess, pct, $"Speed {level} ({pct}%)"));
            }
            return speeds.ToArray();
        }

        foreach (var pct in new[] { 25, 50, 75, 100 })
        {
            speeds.Add(SpeedPreset(client, entity.EntityId, onSuccess, pct, $"{pct}%"));
        }

        if (speedCount > MaxListedSpeeds)
        {
            speeds.Add(new CommandContextItem(new HelperFormPage(
                entity,
                new FanPercentageFormContent(entity, client, onSuccess),
                "Custom percentage…",
                Icons.Fan)));
        }

        return speeds.ToArray();
    }

    // Returns 0 when percentage_step is missing or invalid. Percentages are
    // sent as integers, so more than 100 levels can't be told apart.
    private static int SpeedCount(HaEntity entity)
        => DomainHelpers.TryGetDouble(entity.Attributes, "percentage_step", out var step) && step is > 0 and <= 100
            ? (int)Math.Min(100, Math.Round(100 / step))
            : 0;

    // Rounds down: HA commonly rounds up when mapping a percentage to a
    // level, so 17% on a six-speed fan would select speed 2, not speed 1.
    private static int LevelToPercentage(int level, int speedCount) => level * 100 / speedCount;

    public override void AddDetailRows(in DomainCtx ctx, List<IDetailsElement> rows)
    {
        var entity = ctx.Entity;
        if (entity.Attributes.TryGetValue("percentage", out var pct))
        {
            var v = pct switch { long l => $"{l}%", double d => $"{(int)d}%", _ => null };
            if (v is not null) rows.Add(DomainHelpers.Row("Speed", v));
        }
        if (entity.Attributes.TryGetValue("preset_mode", out var pm) && pm is string pms && !string.IsNullOrEmpty(pms))
            rows.Add(DomainHelpers.Row("Preset", pms));
        if (entity.Attributes.TryGetValue("oscillating", out var osc) && osc is bool b)
            rows.Add(DomainHelpers.Row("Oscillating", b ? "yes" : "no"));
        if (entity.Attributes.TryGetValue("direction", out var dir) && dir is string dirs && !string.IsNullOrEmpty(dirs))
            rows.Add(DomainHelpers.Row("Direction", dirs));
    }

    private static CommandContextItem SpeedPreset(IHaClient client, string entityId, Action onSuccess, int pct, string label)
        => new(new CallServiceCommand(
            client, "fan",
            // turn_on with percentage starts the fan if it was off
            // (matches Raycast and avoids a no-op when state="off").
            "turn_on", entityId,
            label, icon: Icons.Fan,
            extraData: new Dictionary<string, object?> { ["percentage"] = pct },
            onSuccess: onSuccess));
}
