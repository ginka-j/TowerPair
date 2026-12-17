using System;
namespace SpireHost.Driver.Combat;
public struct SelectionRules
{
    /// <summary>Final counts k > 0 the screen can complete with: EffMin..EffMax. EffMin > EffMax = none (the prompt can only be cancelled).</summary>
    public int EffMin;
    public int EffMax;

    /// <summary>A CONFIRM action is needed to finish (manual confirmation, or a real range); otherwise the pick that reaches EffMax completes the prompt.</summary>
    public bool NeedConfirm;

    /// <summary>The close button of a deck screen exists (prefs.Cancelable): CANCEL = empty result.</summary>
    public bool Cancelable;

    /// <summary>Finishing with nothing picked is allowed without a close button: SKIP (skip button of ChooseACard, or a lower bound of 0).</summary>
    public bool ZeroAllowed;

    /// <summary>The bounds published in CardSelectContext.MinSelect / MaxSelect.</summary>
    public int ContextMin;
    public int ContextMax;

    /// <summary>The real screen could not be completed (fewer candidates than the required count) but can be closed: CANCEL is the only action.</summary>
    public bool OnlyCancel;

    /// <summary>The real screen could neither be completed nor closed (it would soft-lock): the frame takes as many cards as there are (driver-spec-combat.md 4.4-2, "defensively min(Min, n)").</summary>
    public bool SoftlockAvoided;

    /// <summary>Is "the prompt ends with k cards" (0 = skip / cancel) an outcome these rules can produce?</summary>
    public readonly bool Allows(int k) => k == 0 ? ZeroAllowed || Cancelable : k >= EffMin && k <= EffMax;

    public static bool IsDeckKind(CardSelectKind kind)
    {
        return kind == CardSelectKind.DeckUpgrade || kind == CardSelectKind.DeckTransform || kind == CardSelectKind.DeckEnchant
            || kind == CardSelectKind.DeckRemoval || kind == CardSelectKind.DeckGeneric;
    }

    public static SelectionRules Compute(SelectionPrompt p, int n)
    {
        // The interval [lo, hi] of final counts the real screen can complete with.
        bool manual;
        int lo;
        int hi;
        int prefMin = p.HasPrefs ? Math.Max(0, p.Prefs.MinSelect) : 0;
        int prefMax = p.HasPrefs ? p.Prefs.MaxSelect : 0;
        switch (p.Kind)
        {
            case CardSelectKind.ChooseACard:
                lo = 1; // the (0, 1) the game passes is not the rule: no skip button unless canSkip
                hi = 1;
                manual = false;
                break;
            case CardSelectKind.HandUpgrade:
                lo = 1;
                hi = 1;
                manual = false;
                break;
            case CardSelectKind.CombatPile:
                lo = Math.Min(prefMin, n);   // NCombatPileCardSelectScreen.UpdateConfirmButton / CheckIfSelectionComplete
                hi = Math.Min(prefMax, n);
                manual = p.Prefs.RequireManualConfirmation;
                break;
            case CardSelectKind.DeckUpgrade:
                lo = prefMax;                // completes only at MaxSelect (NDeckUpgradeSelectScreen.cs:306)
                hi = prefMax;
                manual = p.Prefs.RequireManualConfirmation;
                break;
            case CardSelectKind.DeckEnchant:
            case CardSelectKind.DeckTransform:
            case CardSelectKind.DeckRemoval:
            case CardSelectKind.DeckGeneric:
                // Preview opens at MaxSelect; the confirm button exists only when MinSelect != MaxSelect.
                lo = prefMin;
                hi = prefMin != prefMax ? Math.Min(prefMax, n) : prefMax;
                if (p.Kind == CardSelectKind.DeckEnchant && lo < 1)
                {
                    lo = 1;                  // NDeckEnchantSelectScreen.ConfirmSelection: never with zero cards
                }
                manual = p.Prefs.RequireManualConfirmation;
                break;
            default:                          // Hand, HandDiscard, SimpleGrid, SimpleGridRewards
                lo = prefMin;
                hi = Math.Min(prefMax, n);
                manual = p.HasPrefs && p.Prefs.RequireManualConfirmation;
                break;
        }
        SelectionRules r = default;
        r.Cancelable = p.HasPrefs && p.Prefs.Cancelable && IsDeckKind(p.Kind);
        bool completable = lo <= hi && hi <= n;
        if (!completable)
        {
            // The real screen cannot be completed here (fewer candidates than the required count).
            // Cancelable: the close button is the only exit. Otherwise the real game soft-locks; the frame takes
            // as many cards as there are - the game's own rule when no confirmation is required
            // (CardSelectCmd: "count <= MinSelect -> all") - and counts it.
            if (r.Cancelable)
            {
                r.OnlyCancel = true;
                lo = 1;
                hi = 0;
            }
            else
            {
                r.SoftlockAvoided = true;
                hi = Math.Min(Math.Max(prefMax, 1), n);
                lo = hi;
            }
        }
        r.EffMin = lo;
        r.EffMax = hi;
        bool fixedCount = p.Kind == CardSelectKind.ChooseACard || p.Kind == CardSelectKind.HandUpgrade;
        r.NeedConfirm = !fixedCount && (manual || lo != hi);
        r.ZeroAllowed = (lo == 0 || (p.Kind == CardSelectKind.ChooseACard && p.CanSkip)) && !r.Cancelable;
        r.ContextMin = Math.Max(0, Math.Min(lo, hi));
        r.ContextMax = Math.Max(0, hi);
        if (p.Kind == CardSelectKind.ChooseACard && p.CanSkip)
        {
            r.ContextMin = 0;
        }
        return r;
    }
}
