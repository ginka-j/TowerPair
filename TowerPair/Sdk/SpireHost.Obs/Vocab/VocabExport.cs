using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using MegaCrit.Sts2.Core.Entities.Ascension;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Enchantments;
using MegaCrit.Sts2.Core.Entities.Potions;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.Events.Custom.CrystalSphereEvent;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Combat;

namespace SpireHost.Obs.Vocab;

/// <summary>
/// vocab.json / catalog.json export from the game's model database and localisation tables
/// (obs-schema-v1 section 12, decisions in schema-errata-v1 section V).
///
/// Ordering: per category, 0 = &lt;PAD&gt;, 1 = &lt;UNK&gt;, then (first export) model / string categories in
/// StringComparer.Ordinal order of their names and enum categories in ascending enum value order.
/// Merge (game update): old entries keep their ids, new names are appended in ordinal order, vanished names are
/// marked retired (never deleted, never reused); vocab_version increments only when something changed.
/// </summary>
public static class VocabExport
{
    /// <summary>vocab category -> ModelId.Category of the game (ModelDb.GetCategory: slug of the direct AbstractModel subclass).</summary>
    public static readonly (string Vocab, string Game)[] ModelCategories =
    {
        ("card", "CARD"), ("relic", "RELIC"), ("potion", "POTION"), ("power", "POWER"), ("monster", "MONSTER"),
        ("encounter", "ENCOUNTER"), ("event", "EVENT"), ("enchantment", "ENCHANTMENT"), ("affliction", "AFFLICTION"),
        ("orb", "ORB"), ("act", "ACT"), ("character", "CHARACTER"), ("modifier", "MODIFIER"), ("card_pool", "CARD_POOL"),
        ("relic_pool", "RELIC_POOL"), ("potion_pool", "POTION_POOL"),
    };

    public static readonly (string Name, Type Type)[] EnumCategories =
    {
        ("CardType", typeof(CardType)), ("CardRarity", typeof(CardRarity)), ("TargetType", typeof(TargetType)),
        ("CardKeyword", typeof(CardKeyword)), ("CardTag", typeof(CardTag)), ("CardCostColor", typeof(CardCostColor)),
        ("PileType", typeof(PileType)), ("UnplayableReason", typeof(UnplayableReason)), ("OrbEvokeType", typeof(OrbEvokeType)),
        ("CardMultiplayerConstraint", typeof(CardMultiplayerConstraint)), ("IntentType", typeof(IntentType)),
        ("PowerType", typeof(PowerType)), ("PowerStackType", typeof(PowerStackType)), ("PowerInstanceType", typeof(PowerInstanceType)),
        ("RelicRarity", typeof(RelicRarity)), ("RelicStatus", typeof(RelicStatus)), ("PotionRarity", typeof(PotionRarity)),
        ("PotionUsage", typeof(PotionUsage)), ("EnchantmentStatus", typeof(EnchantmentStatus)), ("HpDisplay", typeof(HpDisplay)),
        ("CombatSide", typeof(CombatSide)), ("PlayerTurnPhase", typeof(PlayerTurnPhase)), ("MapPointType", typeof(MapPointType)),
        ("MapPointState", typeof(MapPointState)), ("RoomType", typeof(RoomType)), ("RewardType", typeof(RewardType)),
        ("GameMode", typeof(GameMode)), ("AscensionLevel", typeof(AscensionLevel)),
        ("ArrowStatus", typeof(CardTag).Assembly.GetType("MegaCrit.Sts2.Core.Entities.FoolArrows.ArrowStatus") ?? typeof(CardTag)),
        ("CrystalSphereItemType", typeof(CrystalSphereItemType)), ("CrystalSphereToolType", typeof(CrystalSphereMinigame.CrystalSphereToolType)),
        ("StaticHoverTip", typeof(StaticHoverTip)),
    };

    public const string RelicOptionKey = "RELIC_OPTION";
    public const string ProceedOptionKey = "PROCEED";
    public const string DialogueSuffix = ".dialogue";

    private static readonly Regex DialogueKey = new Regex(@"^(\w+)\.dialogue\.\d+$", RegexOptions.CultureInvariant);

    /// <summary>
    /// The vocab name of an event option (errata V-6): its TextKey when that is in the vocabulary; otherwise the structural
    /// key - "&lt;EVENT&gt;.dialogue" for dialogue buttons, RELIC_OPTION for an option offering a relic (EventOption.FromRelic,
    /// DollRoom's relic choices whose TextKey is the relic's title text, Models.Events/DollRoom.cs:137); else the TextKey (UNK).
    /// </summary>
    public static string EventOptionName(VocabSet v, string textKey, bool offersRelic)
    {
        VocabSet.Category c = v["event_option_key"];
        if (c.Index.ContainsKey(textKey))
        {
            return textKey;
        }
        Match m = DialogueKey.Match(textKey);
        if (m.Success && c.Index.ContainsKey(m.Groups[1].Value + DialogueSuffix))
        {
            return m.Groups[1].Value + DialogueSuffix;
        }
        return offersRelic ? RelicOptionKey : textKey;
    }
}
