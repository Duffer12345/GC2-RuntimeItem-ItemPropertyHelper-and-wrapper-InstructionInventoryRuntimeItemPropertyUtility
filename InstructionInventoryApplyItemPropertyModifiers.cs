using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using GameCreator.Runtime.Characters;
using GameCreator.Runtime.Common;
using GameCreator.Runtime.Inventory;
using GameCreator.Runtime.Stats;
using GameCreator.Runtime.VisualScripting;
using UnityEngine;

/// <summary>
/// InstructionInventoryApplyItemPropertyModifiers
///
/// This custom Game Creator 2 Instruction (Action) takes a RuntimeItem in a Bag,
/// inspects its Item Properties, and automatically applies or removes Stat
/// Modifiers (for Stats) and value changes (for Attributes) on a target
/// GameObject's Traits component.
///
/// It expects Item Property IDs following the naming conventions you established
/// with the ItemPropertiesBatchTool:
///
///   • Stat-based properties:
///       ID   = "stat-true-affinity"
///       Text = "True Affinity"
///
///       Percentage variant:
///       ID   = "stat-true-affinity-percentage"
///       Text = "True Affinity Percentage"
///
///   • Attribute-based properties:
///       ID   = "attr-health"
///       Text = "Health"
///
///       Percentage variant:
///       ID   = "attr-health-percentage"
///       Text = "Health Percentage"
///
/// The shortened suffix (e.g. "true-affinity") is intelligently mapped back
/// to the full GC2 IDs like "elementaffinitygeneric01---true-affinity" by
/// comparing the suffix after '---'.
///
/// Matching strategy:
///   1. **First-tier (ID-based):**
///        • Take the Stat/Attribute ID string (e.g. "elementaffinitygeneric01---true-affinity").
///        • If it contains '---', use everything after it: "true-affinity".
///        • Compare that "core ID" to the Item Property slug (e.g. "true-affinity").
///        • If equal (case-insensitive), it's a match.
///   2. **Second-tier (DisplayName-based, fallback only):**
///        • If ID-based match fails, we use RuntimeTraitsInspector's TraitEntries.
///        • For each TraitEntry, we slugify its DisplayName ("True Affinity" → "true-affinity").
///        • If that slug matches the Item Property slug, we treat it as a match.
///        • This allows matching even if IDs are non-standard, using the Display Name.
///
/// Usage pattern:
///   • On Equip:
///       Operation = ApplyModifiers
///   • On Unequip:
///       Operation = RemoveModifiers
///
/// For Stats:
///   • Base Item Property (non-percentage):
///       -> Adds/Removes Constant Stat Modifiers via RuntimeStatData.AddModifier/RemoveModifier
///   • Percentage Item Property:
///       -> Adds/Removes Percent Stat Modifiers, translating e.g. 20 (20%) into 0.2
///
/// For Attributes:
///   • Base Item Property (non-percentage):
///       -> Attribute.Value += amount   (Apply)
///       -> Attribute.Value -= amount   (Remove)
///
///   • Percentage Item Property:
///       -> Attribute.Value *= (1 + percent)           (Apply)
///       -> Attribute.Value /= (1 + percent) if != 0   (Remove)
///
/// IMPORTANT:
///   • Attribute "remove" behaviour is symmetric assuming no other changes to that
///     Attribute happen between Apply and Remove. If other systems also change the
///     same Attribute, the net effect may differ, which is inherent to using simple
///     add/multiply logic without storing a baseline.
/// </summary>
[Version(0, 1, 0)]

[Title("Apply Item Property Modifiers")]
[Category("Stats/From Item Properties")]

[Image(typeof(IconStat), ColorTheme.Type.Yellow, typeof(OverlayPlus))]
[Description(
    "Applies or removes Stat Modifiers and Attribute changes on a Traits component " +
    "based on Item Properties of a Runtime Item (using 'stat-'/'attr-' IDs)."
)]

[Parameter("Bag", "The Bag where the Runtime Item lives (usually an Inventory Bag)")]
[Parameter("Runtime Item", "The specific Runtime Item whose Item Properties are read")]
[Parameter("Target", "The GameObject that has the Traits component to modify")]
[Parameter("Operation", "Whether to apply or remove the effects of the Item Properties")]
[Parameter("Ignore Zero Values", "If true, properties with Number = 0 are ignored")]

[Keywords("Item", "Inventory", "Property", "Stat", "Attribute", "Equip", "Unequip")]
[Keywords("Buff", "Debuff", "Modifier", "Percentage", "Flat")]

[Serializable]
public class InstructionInventoryApplyItemPropertyModifiers : Instruction
{
    // ---------------------------------------------------------------------
    // ENUMS
    // ---------------------------------------------------------------------

    /// <summary>
    /// Whether this Instruction applies modifiers (equip/buff) or removes
    /// modifiers (unequip/debuff).
    /// </summary>
    public enum OperationMode
    {
        ApplyModifiers = 0,
        RemoveModifiers = 1
    }

    // ---------------------------------------------------------------------
    // FIELDS - CONFIGURATION
    // ---------------------------------------------------------------------

    [SerializeField]
    [Tooltip("The Bag that holds the Runtime Item (usually an Inventory Bag on a Character).")]
    private PropertyGetGameObject m_Bag = GetGameObjectInventoryBag.Create();

    [SerializeField]
    [Tooltip("The Runtime Item whose Item Properties drive the Stat/Attribute changes.")]
    private PropertyGetRuntimeItem m_RuntimeItem = new PropertyGetRuntimeItem();

    [SerializeField]
    [Tooltip("The GameObject whose Traits (Stats & Attributes) will be modified.")]
    private PropertyGetGameObject m_Target = GetGameObjectPlayer.Create();

    [SerializeField]
    [Tooltip("Whether to apply the Item Property effects, or remove them (reverse).")]
    private OperationMode m_Operation = OperationMode.ApplyModifiers;

    [SerializeField]
    [Tooltip("If true, Item Properties whose Number value is exactly zero are ignored.")]
    private bool m_IgnoreZeroValues = true;

    [SerializeField]
    [Tooltip("Log detailed info to the Console for debugging mappings and operations.")]
    private bool m_VerboseLogging = false;

    // NEW: Optional override for "Damage Percentage" stats
    [SerializeField]
    [Tooltip(
        "If enabled, stat Item Properties whose slug ends with '-damage-percentage' " +
        "(e.g. 'stat-fire-damage-percentage') are treated as FLAT (constant) " +
        "modifiers, even though their ID ends with '-percentage'. This is intended " +
        "for Stats like 'Fire Damage Percentage' that conceptually store a " +
        "percentage-like value, but should be modified additively by items."
    )]
    private bool m_TreatDamagePercentageStatsAsFlat = true;


    // ---------------------------------------------------------------------
    // TITLE (shown in Actions list)
    // ---------------------------------------------------------------------

    public override string Title =>
        $"{m_Operation} from {m_RuntimeItem} -> {m_Target} (via Item Properties)";

    // ---------------------------------------------------------------------
    // RUN
    // ---------------------------------------------------------------------

    protected override Task Run(Args args)
    {
        // STEP 1: Resolve Bag and RuntimeItem -----------------------------------------------

        GameObject bagGO = m_Bag.Get(args);
        if (bagGO == null)
        {
            if (m_VerboseLogging)
            {
                Debug.LogWarning(
                    "[ItemPropertyModifiers] No Bag GameObject resolved. " +
                    "Ensure 'Bag' points to an object with a Bag component."
                );
            }

            return DefaultResult;
        }

        Bag bag = bagGO.Get<Bag>();
        if (bag == null)
        {
            if (m_VerboseLogging)
            {
                Debug.LogWarning(
                    $"[ItemPropertyModifiers] GameObject '{bagGO.name}' has no Bag component."
                );
            }

            return DefaultResult;
        }

        RuntimeItem runtimeItem = m_RuntimeItem.Get(args);
        if (runtimeItem == null)
        {
            if (m_VerboseLogging)
            {
                Debug.LogWarning(
                    "[ItemPropertyModifiers] Runtime Item is null. " +
                    "Check that your PropertyGetRuntimeItem is configured correctly " +
                    "(e.g. Bag_LastItemEquipped, UI_LastItemSelected, etc.)."
                );
            }

            return DefaultResult;
        }

        // STEP 2: Resolve Target Traits ------------------------------------------------------

        GameObject targetGO = m_Target.Get(args);
        if (targetGO == null)
        {
            // As a fallback, we can try the Bag's Wearer if available.
            if (bag.Wearer != null)
            {
                targetGO = bag.Wearer.gameObject;

                if (m_VerboseLogging)
                {
                    Debug.Log(
                        "[ItemPropertyModifiers] Target GameObject was null. " +
                        $"Falling back to Bag Wearer: {targetGO.name}"
                    );
                }
            }
            else
            {
                if (m_VerboseLogging)
                {
                    Debug.LogWarning(
                        "[ItemPropertyModifiers] Target GameObject is null and Bag has no Wearer. " +
                        "Cannot find Traits to modify."
                    );
                }

                return DefaultResult;
            }
        }

        Traits traits = targetGO.Get<Traits>();
        if (traits == null)
        {
            if (m_VerboseLogging)
            {
                Debug.LogWarning(
                    $"[ItemPropertyModifiers] Target '{targetGO.name}' has no Traits component."
                );
            }

            return DefaultResult;
        }

        // STEP 3: Build fast lookup maps for Stats and Attributes ---------------------------

        RuntimeTraitsInspector.GetFullRuntimeMaps(
            traits,
            out Dictionary<string, RuntimeStatData> statMap,
            out Dictionary<string, RuntimeAttributeData> attrMap
        );

        List<RuntimeTraitsInspector.TraitEntry> statEntries =
            RuntimeTraitsInspector.GetRuntimeStats(traits);

        List<RuntimeTraitsInspector.TraitEntry> attrEntries =
            RuntimeTraitsInspector.GetRuntimeAttributes(traits);

        // STEP 4: Iterate through RuntimeItem.Properties ------------------------------------

        if (runtimeItem.Properties == null)
        {
            if (m_VerboseLogging)
            {
                Debug.LogWarning(
                    "[ItemPropertyModifiers] RuntimeItem.Properties is null. " +
                    "This is unexpected; cannot apply modifiers."
                );
            }

            return DefaultResult;
        }

        int appliedStats = 0;
        int appliedAttrs = 0;

        foreach (KeyValuePair<IdString, RuntimeProperty> entry in runtimeItem.Properties)
        {
            IdString propId = entry.Key;
            RuntimeProperty prop = entry.Value;

            if (prop == null) continue;

            // The numeric magnitude of the Item Property. This is what designers
            // will enter (e.g. "+10", "-5", "20" for 20%).
            double value = prop.Number;

            if (m_IgnoreZeroValues && Math.Abs(value) < double.Epsilon)
            {
                // Completely ignore properties with Number == 0 (common for
                // hidden/uninitialized ones).
                continue;
            }

            string idString = propId.String ?? string.Empty;
            if (string.IsNullOrEmpty(idString)) continue;

            // Detect whether this Item Property is Stat- or Attribute-based
            bool isStatProperty = idString.StartsWith("stat-", StringComparison.OrdinalIgnoreCase);
            bool isAttrProperty = idString.StartsWith("attr-", StringComparison.OrdinalIgnoreCase);

            if (!isStatProperty && !isAttrProperty)
            {
                // Not something we should interpret as a Stat/Attribute bridge.
                continue;
            }

            // Detect whether this is a "percentage" property variant.
            bool isPercentageProperty =
                idString.EndsWith("-percentage", StringComparison.OrdinalIgnoreCase);

            // Compute the "slug" used for matching, by stripping:
            //   • "stat-" or "attr-"
            //   • optional "-percentage"
            string slug = ExtractItemPropertyCoreSlug(
                idString,
                isStatProperty,
                isAttrProperty,
                isPercentageProperty
            );

            if (string.IsNullOrEmpty(slug)) continue;

            if (m_VerboseLogging)
            {
                Debug.Log(
                    $"[ItemPropertyModifiers] Found Item Property: ID='{idString}', " +
                    $"Value={value}, isStat={isStatProperty}, isAttr={isAttrProperty}, " +
                    $"isPercentage={isPercentageProperty}, slug='{slug}'"
                );
            }

            // ROUTE A: Stat-based Item Property
            if (isStatProperty)
            {
                RuntimeStatData runtimeStat =
                    FindRuntimeStatBySlug(statMap, statEntries, slug, m_VerboseLogging);

                if (runtimeStat == null) continue;

                // Start from the default classification: based purely on the
                // Item Property ID ending with "-percentage".
                bool percentageForThisStat = isPercentageProperty;

                // ------------------------------------------------------------------
                // SPECIAL CASE:
                //  "Damage Percentage" Stats (e.g. Fire Damage Percentage)
                // ------------------------------------------------------------------
                //
                // These Stats conceptually store a percentage-like number themselves,
                // e.g. Fire Damage Percentage = 150 means "150% of base damage is Fire".
                //
                // For these, we *do not* want the Item Property value to be treated as
                // "a further percentage of that stat". We want a flat additive delta,
                // e.g. Item Property Number = +10 -> +10 points to the stat.
                //
                // Our Item Properties for such stats look like:
                //   ID   = "stat-fire-damage-percentage"
                //   slug = "fire-damage-percentage"
                //
                // So we detect them by slug ending with "-damage-percentage".
                if (m_TreatDamagePercentageStatsAsFlat &&
                    isPercentageProperty && // ID ends with "-percentage"
                    slug.EndsWith("-damage-percentage", StringComparison.OrdinalIgnoreCase))
                {
                    percentageForThisStat = false; // force FLAT/constant modifier

                    if (m_VerboseLogging)
                    {
                        Debug.Log(
                            "[ItemPropertyModifiers] Overriding percentage handling for " +
                            $"Damage Percentage stat (slug='{slug}'). Treating Item Property " +
                            "as a FLAT Constant modifier instead of Percent."
                        );
                    }
                }

                // Now apply using the possibly overridden flag
                ApplyOrRemoveOnStat(runtimeStat, value, percentageForThisStat);
                appliedStats++;
                continue;
            }


            // ROUTE B: Attribute-based Item Property
            if (isAttrProperty)
            {
                RuntimeAttributeData runtimeAttr =
                    FindRuntimeAttributeBySlug(attrMap, attrEntries, slug, m_VerboseLogging);

                if (runtimeAttr == null) continue;

                ApplyOrRemoveOnAttribute(runtimeAttr, value, isPercentageProperty);
                appliedAttrs++;
                continue;
            }
        }

        if (m_VerboseLogging)
        {
            Debug.Log(
                $"[ItemPropertyModifiers] Operation={m_Operation}. " +
                $"Stats affected: {appliedStats}, Attributes affected: {appliedAttrs} " +
                $"on '{targetGO.name}' from RuntimeItem '{runtimeItem.ItemID.String}'."
            );
        }

        return DefaultResult;
    }

    // ---------------------------------------------------------------------
    // HELPER: EXTRACT CORE SLUG FROM ITEM PROPERTY ID
    // ---------------------------------------------------------------------

    private static string ExtractItemPropertyCoreSlug(
        string idString,
        bool isStatProperty,
        bool isAttrProperty,
        bool isPercentageProperty
    )
    {
        if (string.IsNullOrEmpty(idString)) return string.Empty;

        string work = idString;

        if (isStatProperty)
        {
            work = work.Substring("stat-".Length);
        }
        else if (isAttrProperty)
        {
            work = work.Substring("attr-".Length);
        }

        if (isPercentageProperty && work.EndsWith("-percentage", StringComparison.OrdinalIgnoreCase))
        {
            work = work.Substring(0, work.Length - "-percentage".Length);
        }

        return work;
    }

    // ---------------------------------------------------------------------
    // HELPER: FIND RUNTIME STAT BY SLUG
    // ---------------------------------------------------------------------

    private RuntimeStatData FindRuntimeStatBySlug(
        Dictionary<string, RuntimeStatData> statMap,
        List<RuntimeTraitsInspector.TraitEntry> statEntries,
        string slug,
        bool verbose
    )
    {
        if (statMap == null || statMap.Count == 0) return null;

        // First-tier: match against Stat ID core (after '---').
        foreach (KeyValuePair<string, RuntimeStatData> kvp in statMap)
        {
            string fullId = kvp.Key;
            string coreId = ExtractCoreIdFromFullId(fullId);

            if (string.Equals(coreId, slug, StringComparison.OrdinalIgnoreCase))
            {
                if (verbose)
                {
                    Debug.Log(
                        $"[ItemPropertyModifiers] (ID match) Stat slug '{slug}' -> full ID '{fullId}'."
                    );
                }

                return kvp.Value;
            }
        }

        // Second-tier (fallback): match against DisplayName slug from TraitEntries.
        if (statEntries != null)
        {
            foreach (RuntimeTraitsInspector.TraitEntry entry in statEntries)
            {
                if (string.IsNullOrEmpty(entry.DisplayName)) continue;

                string displaySlug = SlugifyDisplayName(entry.DisplayName);
                if (string.IsNullOrEmpty(displaySlug)) continue;

                if (string.Equals(displaySlug, slug, StringComparison.OrdinalIgnoreCase))
                {
                    if (statMap.TryGetValue(entry.ID, out RuntimeStatData statData))
                    {
                        if (verbose)
                        {
                            Debug.Log(
                                $"[ItemPropertyModifiers] (DisplayName match) Stat slug '{slug}' " +
                                $"-> DisplayName '{entry.DisplayName}' -> ID '{entry.ID}'."
                            );
                        }

                        return statData;
                    }
                }
            }
        }

        if (verbose)
        {
            Debug.LogWarning(
                $"[ItemPropertyModifiers] No Stat found whose ID core or DisplayName " +
                $"matches slug '{slug}'."
            );
        }

        return null;
    }

    // ---------------------------------------------------------------------
    // HELPER: FIND RUNTIME ATTRIBUTE BY SLUG
    // ---------------------------------------------------------------------

    private RuntimeAttributeData FindRuntimeAttributeBySlug(
        Dictionary<string, RuntimeAttributeData> attrMap,
        List<RuntimeTraitsInspector.TraitEntry> attrEntries,
        string slug,
        bool verbose
    )
    {
        if (attrMap == null || attrMap.Count == 0) return null;

        // First-tier: ID-based matching.
        foreach (KeyValuePair<string, RuntimeAttributeData> kvp in attrMap)
        {
            string fullId = kvp.Key;
            string coreId = ExtractCoreIdFromFullId(fullId);

            if (string.Equals(coreId, slug, StringComparison.OrdinalIgnoreCase))
            {
                if (verbose)
                {
                    Debug.Log(
                        $"[ItemPropertyModifiers] (ID match) Attribute slug '{slug}' -> full ID '{fullId}'."
                    );
                }

                return kvp.Value;
            }
        }

        // Second-tier (fallback): DisplayName-based matching.
        if (attrEntries != null)
        {
            foreach (RuntimeTraitsInspector.TraitEntry entry in attrEntries)
            {
                if (string.IsNullOrEmpty(entry.DisplayName)) continue;

                string displaySlug = SlugifyDisplayName(entry.DisplayName);
                if (string.IsNullOrEmpty(displaySlug)) continue;

                if (string.Equals(displaySlug, slug, StringComparison.OrdinalIgnoreCase))
                {
                    if (attrMap.TryGetValue(entry.ID, out RuntimeAttributeData attrData))
                    {
                        if (verbose)
                        {
                            Debug.Log(
                                $"[ItemPropertyModifiers] (DisplayName match) Attribute slug '{slug}' " +
                                $"-> DisplayName '{entry.DisplayName}' -> ID '{entry.ID}'."
                            );
                        }

                        return attrData;
                    }
                }
            }
        }

        if (verbose)
        {
            Debug.LogWarning(
                $"[ItemPropertyModifiers] No Attribute found whose ID core or DisplayName " +
                $"matches slug '{slug}'."
            );
        }

        return null;
    }

    // ---------------------------------------------------------------------
    // HELPER: EXTRACT CORE ID FROM FULL GC2 ID
    // ---------------------------------------------------------------------

    private static string ExtractCoreIdFromFullId(string fullId)
    {
        if (string.IsNullOrEmpty(fullId)) return fullId;

        int idx = fullId.IndexOf("---", StringComparison.Ordinal);
        if (idx >= 0 && idx + 3 < fullId.Length)
        {
            return fullId.Substring(idx + 3);
        }

        return fullId;
    }

    // ---------------------------------------------------------------------
    // HELPER: SLUGIFY DISPLAY NAME
    // ---------------------------------------------------------------------

    private static string SlugifyDisplayName(string displayName)
    {
        if (string.IsNullOrEmpty(displayName)) return string.Empty;

        string s = displayName.Trim().ToLowerInvariant();
        List<char> chars = new List<char>();
        bool lastWasDash = false;

        foreach (char c in s)
        {
            if (char.IsLetterOrDigit(c))
            {
                chars.Add(c);
                lastWasDash = false;
            }
            else if (c == ' ' || c == '_' || c == '-')
            {
                if (!lastWasDash)
                {
                    chars.Add('-');
                    lastWasDash = true;
                }
            }
            // All other characters are ignored.
        }

        string result = new string(chars.ToArray()).Trim('-');
        return result;
    }

    // ---------------------------------------------------------------------
    // HELPER: APPLY/REMOVE ON STAT
    // ---------------------------------------------------------------------

    /// <summary>
    /// Applies or removes the effect of an Item Property on a RuntimeStatData.
    ///
    /// For base properties (non-percentage):
    ///   • Operation = ApplyModifiers  -> Add Constant modifier with 'value'
    ///   • Operation = RemoveModifiers -> Remove Constant modifier with 'value'
    ///
    /// For percentage properties:
    ///   • Operation = ApplyModifiers
    ///         -> Add Percent modifier with valueAsFraction = value / 100
    ///   • Operation = RemoveModifiers
    ///         -> Remove Percent modifier with the same valueAsFraction
    ///
    /// Example:
    ///   Item Property Number = 20 (20%)
    ///       -> valueAsFraction = 0.2
    ///       -> AddModifier(Percent, 0.2) => +20%
    /// </summary>
    private void ApplyOrRemoveOnStat(
        RuntimeStatData runtimeStat,
        double value,
        bool isPercentageProperty
    )
    {
        if (runtimeStat == null) return;

        bool isApply = (m_Operation == OperationMode.ApplyModifiers);

        if (!isPercentageProperty)
        {
            // FLAT / CONSTANT MODIFIER
            if (isApply)
            {
                runtimeStat.AddModifier(ModifierType.Constant, value);

                if (m_VerboseLogging)
                {
                    Debug.Log(
                        $"[ItemPropertyModifiers] Applied CONSTANT Stat Modifier {value}."
                    );
                }
            }
            else
            {
                runtimeStat.RemoveModifier(ModifierType.Constant, value);

                if (m_VerboseLogging)
                {
                    Debug.Log(
                        $"[ItemPropertyModifiers] Removed CONSTANT Stat Modifier {value}."
                    );
                }
            }
        }
        else
        {
            // PERCENTAGE MODIFIER (Item Property value expressed as 0-100%)
            double fraction = value / 100.0;

            if (isApply)
            {
                runtimeStat.AddModifier(ModifierType.Percent, fraction);

                if (m_VerboseLogging)
                {
                    Debug.Log(
                        $"[ItemPropertyModifiers] Applied PERCENT Stat Modifier {value}% (fraction {fraction})."
                    );
                }
            }
            else
            {
                runtimeStat.RemoveModifier(ModifierType.Percent, fraction);

                if (m_VerboseLogging)
                {
                    Debug.Log(
                        $"[ItemPropertyModifiers] Removed PERCENT Stat Modifier {value}% (fraction {fraction})."
                    );
                }
            }
        }
    }

    // ---------------------------------------------------------------------
    // HELPER: APPLY/REMOVE ON ATTRIBUTE
    // ---------------------------------------------------------------------

    private void ApplyOrRemoveOnAttribute(
        RuntimeAttributeData runtimeAttr,
        double value,
        bool isPercentageProperty
    )
    {
        if (runtimeAttr == null) return;

        bool isApply = (m_Operation == OperationMode.ApplyModifiers);

        if (!isPercentageProperty)
        {
            double original = runtimeAttr.Value;
            double delta = isApply ? value : -value;
            runtimeAttr.Value = original + delta;

            if (m_VerboseLogging)
            {
                Debug.Log(
                    $"[ItemPropertyModifiers] {(isApply ? "Applied" : "Removed")} " +
                    $"CONSTANT Attribute delta {value} -> " +
                    $"new Value={runtimeAttr.Value} (was {original})."
                );
            }
        }
        else
        {
            double fraction = value / 100.0;
            double factor = 1.0 + fraction;

            if (Math.Abs(factor) < double.Epsilon)
            {
                if (m_VerboseLogging)
                {
                    Debug.LogWarning(
                        "[ItemPropertyModifiers] Skipping Attribute percentage change " +
                        "because factor would be zero."
                    );
                }

                return;
            }

            double original = runtimeAttr.Value;

            if (isApply)
            {
                runtimeAttr.Value = original * factor;

                if (m_VerboseLogging)
                {
                    Debug.Log(
                        $"[ItemPropertyModifiers] Applied PERCENT Attribute change {value}% " +
                        $"(factor {factor}) -> new Value={runtimeAttr.Value} (was {original})."
                    );
                }
            }
            else
            {
                runtimeAttr.Value = original / factor;

                if (m_VerboseLogging)
                {
                    Debug.Log(
                        $"[ItemPropertyModifiers] Removed PERCENT Attribute change {value}% " +
                        $"(factor {factor}) -> new Value={runtimeAttr.Value} (was {original})."
                    );
                }
            }
        }
    }
}


//ItemPropertiesBatchTool option
//For these {Element} Damage Percentage Stats, make sure you disable the “Skip Stats/Attributes containing 'percentage'” toggle (m_ExcludePercentageStats) when generating properties, or they’ll never get properties in the first place.
