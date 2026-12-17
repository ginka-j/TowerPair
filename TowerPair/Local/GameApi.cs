using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.ValueProps;

namespace TowerPair.Local;

// Resolve the few incompatible members once, before installing hooks. Neither
// game's removed members (including the new enum type) may be static references
// in the shared DLL. Use typed calls in the encoder's per-card hot path.
internal static class GameApi
{
    internal delegate List<DamageResult> Preview(IRunState run, ICombatState? combat,
        Creature target, decimal amount, ValueProp props, Creature? dealer, CardModel? card);

    internal static readonly Preview Damage;
    internal static readonly Func<Player, CardTag, bool> HasMelody;
    internal static readonly Func<ConductorsBaton, bool> BatonArmed;
    private static readonly bool UsesTiming;

    static GameApi()
    {
        var args = typeof(Preview).GetMethod("Invoke")!.GetParameters()
            .Select(p => Expression.Parameter(p.ParameterType, p.Name)).ToArray();
        var parameters = args.Select(p => p.Type).ToArray();
        var legacy = typeof(CreatureCmd).GetMethod("GetDamageResultsPreview", parameters);
        UsesTiming = legacy == null;
        if (legacy != null)
        {
            Damage = legacy.CreateDelegate<Preview>();
            HasMelody = Melody("PlayedThisTurn");
            var spent = Field<bool>("_triggeredThisTurn");
            BatonArmed = baton => !spent(baton);
            return;
        }

        var timing = typeof(Creature).Assembly.GetType(
            "MegaCrit.Sts2.Core.Entities.Creatures.DamagePreviewTiming", true)!;
        var method = typeof(CreatureCmd).GetMethod("GetDamageResultsPreview", [.. parameters, timing])
            ?? throw new MissingMethodException(nameof(CreatureCmd), "GetDamageResultsPreview");
        // These are all direct card attacks. Delayed poison uses a different path.
        var immediate = Expression.Constant(Enum.Parse(timing, "Immediate"), timing);
        Damage = Expression.Lambda<Preview>(Expression.Call(method, [.. args, immediate]), args).Compile();
        HasMelody = Melody("HasMelody");
        var completion = typeof(MelodyCmd).GetMethod("AllMelodiesCompletion", [typeof(Player)])!
            .CreateDelegate<Func<Player, int?>>();
        var triggered = Field<HashSet<int>>("_triggeredCompletions");
        // Since 0.115, losing all melodies allows another completion this turn.
        BatonArmed = baton => completion(baton.Owner) is not int id || !triggered(baton).Contains(id);
    }

    private static Func<Player, CardTag, bool> Melody(string name) =>
        typeof(MelodyCmd).GetMethod(name, [typeof(Player), typeof(CardTag)])!
            .CreateDelegate<Func<Player, CardTag, bool>>();

    private static Func<ConductorsBaton, T> Field<T>(string name)
    {
        var baton = Expression.Parameter(typeof(ConductorsBaton));
        var field = typeof(ConductorsBaton).GetField(name,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(nameof(ConductorsBaton), name);
        return Expression.Lambda<Func<ConductorsBaton, T>>(Expression.Field(baton, field), baton).Compile();
    }

    // 0.115 waits for a separate exit notice from every seat before leaving
    // the shop. Only the local offline companion lacks its own game client.
    private static Func<RunLocation, INetMessage>? exitNotice;

    internal static void Install(Harmony hooks, string version)
    {
        if (UsesTiming != (version == "v0.115.0"))
            throw new InvalidOperationException("Game version and combat API do not match");
        if (version != "v0.115.0") return;
        var sync = typeof(MerchantSynchronizer);
        var packet = sync.Assembly.GetType(
            "MegaCrit.Sts2.Core.Multiplayer.Messages.Game.Sync.ExitingMerchantRoomMessage", true)!;
        var location = Expression.Parameter(typeof(RunLocation));
        var notice = Expression.MemberInit(Expression.New(packet),
            Expression.Bind(packet.GetProperty("Location")!, location));
        exitNotice = Expression.Lambda<Func<RunLocation, INetMessage>>(
            Expression.Convert(notice, typeof(INetMessage)), location).Compile();
        var leaving = sync.GetMethod("BeforeLocalMerchantExited", Type.EmptyTypes)
            ?? throw new MissingMethodException(sync.FullName, "BeforeLocalMerchantExited");
        hooks.Patch(leaving, postfix: new HarmonyMethod(typeof(GameApi), nameof(ShopExit)));
    }

    private static void ShopExit(MerchantSynchronizer __instance)
    {
        if (!Entry.Here(out var channel, out var run) ||
            __instance != RunManager.Instance.MerchantSynchronizer) return;
        var location = RunManager.Instance.RunLocationTargetedBuffer.CurrentLocation;
        channel.Later(() =>
        {
            if (!channel.Owns(run) || __instance != RunManager.Instance.MerchantSynchronizer ||
                !location.Equals(RunManager.Instance.RunLocationTargetedBuffer.CurrentLocation)) return;
            channel.Receive(run, exitNotice!(location));
            Entry.Log("Companion left shop");
        });
    }
}
