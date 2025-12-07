using System;
using System.Collections.Generic;
using UnityEngine;
using GameCreator.Runtime.Common;
using GameCreator.Runtime.Inventory;

// ============================================================================
//  ItemPropertyHelper
//  ---------------------------------------------------------------------------
//  A central, reusable helper for working with Game Creator 2 Inventory
//  RuntimeItems and their Item Properties.
//
//  This file is deliberately verbose and heavily commented so that it serves
//  as a reference for:
//
//      • How RuntimeItems store Item Properties internally.
//      • How to correctly look up a specific Item Property by ID.
//      • How to read (GET) the Number, Text, Color and Icon fields.
//      • How to safely modify (SET) the Number and Text fields at runtime.
//
//  ---------------------------------------------------------------------------
//  1. HOW ITEM PROPERTIES ARE STORED ON A RUNTIME ITEM
//  ---------------------------------------------------------------------------
//
//  From GC2’s source:
//
//      RuntimeItem has:
//          public RuntimeProperties Properties => this.m_Properties;
//
//      where RuntimeProperties derives from TSerializableDictionary<IdString, RuntimeProperty>.
//
//      Conceptually:
//
//          Dictionary<IdString, RuntimeProperty> properties;
//
//  So every RuntimeItem instance carries its own dictionary of RuntimeProperty
//  values, keyed by an IdString (the property’s ID).
//
//  ---------------------------------------------------------------------------
//  2. WHAT A RUNTIMEPROPERTY CONTAINS
//  ---------------------------------------------------------------------------
//
//  A RuntimeProperty (simplified) exposes:
//
//      public IdString ID        { get; }
//      public float    Number    { get; set; }   // base numeric value
//      public string   Text      { get; set; }   // text value (e.g. “+10% STR”)
//      public Sprite   Icon      { get; }        // icon set on the Item’s Property
//      public Color    Color     { get; }        // color set on the Item’s Property
//
//      public float GetTotalNumber(RuntimeItem runtimeItem);
//
//  Key points:
//
//      • Number:
//          The base numeric value on this RuntimeItem’s copy of the property.
//          This can be changed at runtime (settable).
//
//      • Text:
//          The text value for this property. Also settable at runtime.
//
//      • Icon & Color:
//          These are **read-only runtime mirrors** of the property’s icon and
//          color defined on the Item asset itself. They are not settable on
//          RuntimeProperty (get-only).
//
//      • GetTotalNumber(runtimeItem):
//          Returns the “effective” numeric value, including contributions from
//          attachments and sockets (other RuntimeItems attached to this one).
//
//  ---------------------------------------------------------------------------
//  3. WHAT THIS HELPER CLASS PROVIDES
//  ---------------------------------------------------------------------------
//
//  A. GET helpers (safe convenience wrappers):
//
//      • Number (total, including attachments)
//          - GetItemPropertyNumber(string idOrSubstring)
//          - TryGetItemPropertyNumber(string idOrSubstring, out float)
//          - TryGetItemPropertyNumber(IdString id, out float)
//
//      • Number (base, ignoring attachments)
//          - GetBaseItemPropertyNumber(string idOrSubstring)
//          - TryGetBaseItemPropertyNumber(string idOrSubstring, out float)
//
//      • Text
//          - GetItemPropertyText(string idOrSubstring)
//          - TryGetItemPropertyText(string idOrSubstring, out string)
//          - TryGetItemPropertyText(IdString id, out string)
//
//      • Color
//          - GetItemPropertyColor(string idOrSubstring)
//          - TryGetItemPropertyColor(string idOrSubstring, out Color)
//          - TryGetItemPropertyColor(IdString id, out Color)
//
//      • Icon
//          - GetItemPropertyIcon(string idOrSubstring)
//          - TryGetItemPropertyIcon(string idOrSubstring, out Sprite)
//          - TryGetItemPropertyIcon(IdString id, out Sprite)
//
//  B. SET helpers (only for fields that GC2 allows you to change):
//
//      • Number:
//          - SetItemPropertyNumber(string idOrSubstring, float newValue)
//          - TrySetItemPropertyNumber(string idOrSubstring, float newValue, out bool)
//          - TrySetItemPropertyNumber(IdString id, float newValue)
//
//      • Text:
//          - SetItemPropertyText(string idOrSubstring, string newText)
//          - TrySetItemPropertyText(string idOrSubstring, string newText, out bool)
//          - TrySetItemPropertyText(IdString id, string newText)
//
//      NOTE: Color and Icon are **read-only** in RuntimeProperty, so we do
//            NOT provide setters for them here. If you ever need to change
//            them globally, you would do so on the Item’s Property asset,
//            not on the RuntimeItem.
//
//  C. Two-tier lookup when you pass a string:
//
//      When you pass a string ID (rather than a GC2 IdString), the helper
//      will:
//
//          1) First try to match IdString.String exactly (case-insensitive).
//          2) If no exact match is found, it will look for the first property
//             whose IdString.String *contains* your search text
//             (case-insensitive).
//
//      This makes it convenient to use shorthand IDs or partial IDs when
//      prototyping or building tools.
//
//  ---------------------------------------------------------------------------
//  4. DESIGN: Get vs TryGet
//  ---------------------------------------------------------------------------
//
//      • Get… methods:
//          - Return some value (or a sensible default).
//          - Log an error if something goes wrong.
//          - No exceptions thrown, but you do get feedback in the Console.
//
//      • TryGet… methods:
//          - Return true/false.
//          - Output the value via an out parameter.
//          - Do not log unless there is a genuinely unexpected misuse.
//
//  This mirrors typical C# patterns (TryParse, etc.) and lets you use the
//  style you prefer in a given situation.
//
// ============================================================================

public static class ItemPropertyHelper
{
    // =====================================================================
    // SECTION A: NUMBER (TOTAL VALUE via GetTotalNumber)
    // =====================================================================

    /// <summary>
    /// Returns the total numeric value of the Item Property with the given
    /// string ID (or substring) on a RuntimeItem.
    ///
    /// Matching with a string ID follows two steps:
    ///
    ///   1) Exact match (case-insensitive) against IdString.String.
    ///   2) If not found, first property whose IdString.String contains the
    ///      search text (case-insensitive).
    ///
    /// Uses RuntimeProperty.GetTotalNumber(runtimeItem), so sockets /
    /// attachments are included.
    ///
    /// Returns 0f on failure and logs a helpful error.
    /// </summary>
    public static float GetItemPropertyNumber(RuntimeItem runtimeItem, string propertyIdOrSubstring)
    {
        if (!TryGetItemPropertyNumber(runtimeItem, propertyIdOrSubstring, out float value))
        {
            return 0f;
        }

        return value;
    }

    /// <summary>
    /// Tries to get the total numeric value (including attachments) for a
    /// property identified by a string ID or substring.
    /// </summary>
    public static bool TryGetItemPropertyNumber(RuntimeItem runtimeItem, string propertyIdOrSubstring, out float value)
    {
        value = 0f;

        if (!TryFindItemProperty(runtimeItem, propertyIdOrSubstring, out RuntimeProperty property))
        {
            return false;
        }

        value = property.GetTotalNumber(runtimeItem); // total value
        return true;
    }

    /// <summary>
    /// Tries to get the total numeric value using a GC2 IdString as the key.
    /// This is the canonical GC2 pattern: Properties.TryGetValue(id, out prop).
    /// </summary>
    public static bool TryGetItemPropertyNumber(RuntimeItem runtimeItem, IdString propertyId, out float value)
    {
        value = 0f;

        if (!TryFindItemProperty(runtimeItem, propertyId, out RuntimeProperty property))
        {
            return false;
        }

        value = property.GetTotalNumber(runtimeItem);
        return true;
    }

    // ---------------------------------------------------------------------
    // BASE NUMBER (without attachments)
    // ---------------------------------------------------------------------

    /// <summary>
    /// Returns the "base" numeric value stored in RuntimeProperty.Number
    /// (ignores attachments). Uses the same two-tier string ID lookup.
    /// </summary>
    public static float GetBaseItemPropertyNumber(RuntimeItem runtimeItem, string propertyIdOrSubstring)
    {
        if (!TryGetBaseItemPropertyNumber(runtimeItem, propertyIdOrSubstring, out float value))
        {
            return 0f;
        }

        return value;
    }

    /// <summary>
    /// Tries to get the base numeric value stored in RuntimeProperty.Number,
    /// ignoring attachments. Useful for seeing the "local" value only.
    /// </summary>
    public static bool TryGetBaseItemPropertyNumber(RuntimeItem runtimeItem, string propertyIdOrSubstring, out float value)
    {
        value = 0f;

        if (!TryFindItemProperty(runtimeItem, propertyIdOrSubstring, out RuntimeProperty property))
        {
            return false;
        }

        value = property.Number;
        return true;
    }

    // =====================================================================
    // SECTION B: TEXT
    // =====================================================================

    /// <summary>
    /// Returns the Text value of an Item Property (or empty string on failure).
    ///
    /// Uses the same two-tier string ID lookup as GetItemPropertyNumber.
    /// </summary>
    public static string GetItemPropertyText(RuntimeItem runtimeItem, string propertyIdOrSubstring)
    {
        if (!TryGetItemPropertyText(runtimeItem, propertyIdOrSubstring, out string text))
        {
            return string.Empty;
        }

        return text;
    }

    /// <summary>
    /// Tries to get the Text value of an Item Property using a string ID or
    /// substring.
    /// </summary>
    public static bool TryGetItemPropertyText(RuntimeItem runtimeItem, string propertyIdOrSubstring, out string text)
    {
        text = string.Empty;

        if (!TryFindItemProperty(runtimeItem, propertyIdOrSubstring, out RuntimeProperty property))
        {
            return false;
        }

        text = property.Text;
        return true;
    }

    /// <summary>
    /// Tries to get the Text value of an Item Property using a GC2 IdString.
    /// </summary>
    public static bool TryGetItemPropertyText(RuntimeItem runtimeItem, IdString propertyId, out string text)
    {
        text = string.Empty;

        if (!TryFindItemProperty(runtimeItem, propertyId, out RuntimeProperty property))
        {
            return false;
        }

        text = property.Text;
        return true;
    }

    // =====================================================================
    // SECTION C: COLOR (READ-ONLY)
    // =====================================================================

    /// <summary>
    /// Returns the Color value of an Item Property (or Color.white on failure).
    ///
    /// This reads RuntimeProperty.Color, which is a read-only mirror of the
    /// underlying Item Property’s color.
    /// </summary>
    public static Color GetItemPropertyColor(RuntimeItem runtimeItem, string propertyIdOrSubstring)
    {
        if (!TryGetItemPropertyColor(runtimeItem, propertyIdOrSubstring, out Color color))
        {
            return Color.white;
        }

        return color;
    }

    /// <summary>
    /// Tries to get the Color value of an Item Property using a string ID or
    /// substring.
    /// </summary>
    public static bool TryGetItemPropertyColor(RuntimeItem runtimeItem, string propertyIdOrSubstring, out Color color)
    {
        color = Color.white;

        if (!TryFindItemProperty(runtimeItem, propertyIdOrSubstring, out RuntimeProperty property))
        {
            return false;
        }

        color = property.Color;
        return true;
    }

    /// <summary>
    /// Tries to get the Color value of an Item Property using a GC2 IdString.
    /// </summary>
    public static bool TryGetItemPropertyColor(RuntimeItem runtimeItem, IdString propertyId, out Color color)
    {
        color = Color.white;

        if (!TryFindItemProperty(runtimeItem, propertyId, out RuntimeProperty property))
        {
            return false;
        }

        color = property.Color;
        return true;
    }

    // =====================================================================
    // SECTION D: ICON (READ-ONLY)
    // =====================================================================

    /// <summary>
    /// Returns the Icon (Sprite) value of an Item Property (or null on failure).
    ///
    /// This reads RuntimeProperty.Icon, which is a read-only mirror of the
    /// underlying Item Property’s icon.
    /// </summary>
    public static Sprite GetItemPropertyIcon(RuntimeItem runtimeItem, string propertyIdOrSubstring)
    {
        if (!TryGetItemPropertyIcon(runtimeItem, propertyIdOrSubstring, out Sprite icon))
        {
            return null;
        }

        return icon;
    }

    /// <summary>
    /// Tries to get the Icon (Sprite) value of an Item Property using a
    /// string ID or substring.
    /// </summary>
    public static bool TryGetItemPropertyIcon(RuntimeItem runtimeItem, string propertyIdOrSubstring, out Sprite icon)
    {
        icon = null;

        if (!TryFindItemProperty(runtimeItem, propertyIdOrSubstring, out RuntimeProperty property))
        {
            return false;
        }

        icon = property.Icon;
        return true;
    }

    /// <summary>
    /// Tries to get the Icon (Sprite) value of an Item Property using a
    /// GC2 IdString.
    /// </summary>
    public static bool TryGetItemPropertyIcon(RuntimeItem runtimeItem, IdString propertyId, out Sprite icon)
    {
        icon = null;

        if (!TryFindItemProperty(runtimeItem, propertyId, out RuntimeProperty property))
        {
            return false;
        }

        icon = property.Icon;
        return true;
    }

    // =====================================================================
    // SECTION E: SETTERS (ONLY FOR Number AND Text)
    // =====================================================================

    // NOTE:
    //  We only provide setters for fields that GC2 exposes as settable on
    //  RuntimeProperty:
    //
    //      • property.Number (settable)
    //      • property.Text   (settable)
    //
    //  Color and Icon are read-only, so there are no Color/Icon setters here.

    // 1) NUMBER -------------------------------------------------------------

    public static bool TrySetItemPropertyNumber(RuntimeItem runtimeItem, string propertyIdOrSubstring, float newValue)
    {
        if (!TryFindItemProperty(runtimeItem, propertyIdOrSubstring, out RuntimeProperty property))
        {
            return false;
        }

        property.Number = newValue;
        return true;
    }

    public static bool TrySetItemPropertyNumber(RuntimeItem runtimeItem, IdString propertyId, float newValue)
    {
        if (!TryFindItemProperty(runtimeItem, propertyId, out RuntimeProperty property))
        {
            return false;
        }

        property.Number = newValue;
        return true;
    }

    public static void SetItemPropertyNumber(RuntimeItem runtimeItem, string propertyIdOrSubstring, float newValue)
    {
        if (!TrySetItemPropertyNumber(runtimeItem, propertyIdOrSubstring, newValue))
        {
            Debug.LogError($"[ItemPropertyHelper] Failed to SetItemPropertyNumber on '{runtimeItem}' for ID '{propertyIdOrSubstring}'.");
        }
    }

    // 2) TEXT ---------------------------------------------------------------

    public static bool TrySetItemPropertyText(RuntimeItem runtimeItem, string propertyIdOrSubstring, string newText)
    {
        if (!TryFindItemProperty(runtimeItem, propertyIdOrSubstring, out RuntimeProperty property))
        {
            return false;
        }

        property.Text = newText ?? string.Empty;
        return true;
    }

    public static bool TrySetItemPropertyText(RuntimeItem runtimeItem, IdString propertyId, string newText)
    {
        if (!TryFindItemProperty(runtimeItem, propertyId, out RuntimeProperty property))
        {
            return false;
        }

        property.Text = newText ?? string.Empty;
        return true;
    }

    public static void SetItemPropertyText(RuntimeItem runtimeItem, string propertyIdOrSubstring, string newText)
    {
        if (!TrySetItemPropertyText(runtimeItem, propertyIdOrSubstring, newText))
        {
            Debug.LogError($"[ItemPropertyHelper] Failed to SetItemPropertyText on '{runtimeItem}' for ID '{propertyIdOrSubstring}'.");
        }
    }

    // =====================================================================
    // SECTION F: CORE LOOKUP HELPERS
    // =====================================================================

    /// <summary>
    /// Core lookup: find a RuntimeProperty on a RuntimeItem by IdString.
    ///
    /// This matches the canonical GC2 pattern used in official PropertyGet
    /// scripts:
    ///
    ///     runtimeItem.Properties.TryGetValue(id, out RuntimeProperty prop)
    /// </summary>
    private static bool TryFindItemProperty(RuntimeItem runtimeItem, IdString propertyId, out RuntimeProperty property)
    {
        property = default;

        if (runtimeItem == null)
        {
            Debug.LogError("[ItemPropertyHelper] RuntimeItem is NULL.");
            return false;
        }

        if (propertyId == IdString.EMPTY)
        {
            Debug.LogError("[ItemPropertyHelper] Property IdString is EMPTY.");
            return false;
        }

        RuntimeProperties propsDict = runtimeItem.Properties;
        if (propsDict == null)
        {
            Debug.LogError($"[ItemPropertyHelper] RuntimeItem '{runtimeItem}' has NULL Properties.");
            return false;
        }

        if (!propsDict.TryGetValue(propertyId, out property))
        {
            Debug.LogError(
                $"[ItemPropertyHelper] RuntimeItem '{runtimeItem}' does not contain an Item Property " +
                $"with IdString '{propertyId}'."
            );
            return false;
        }

        return true;
    }

    /// <summary>
    /// Core lookup: find a RuntimeProperty by a *string* ID or substring.
    ///
    /// Matching rules:
    ///
    ///   1) Exact match (case-insensitive) against IdString.String.
    ///   2) If no exact match, first IdString.String that contains the search
    ///      text (case-insensitive).
    ///
    /// This allows flexible usage such as:
    ///     - "weapon-damage-base"
    ///     - "damage-base"
    ///     - "rarity"
    /// </summary>
    private static bool TryFindItemProperty(RuntimeItem runtimeItem, string propertyIdOrSubstring, out RuntimeProperty property)
    {
        property = default;

        if (runtimeItem == null)
        {
            Debug.LogError("[ItemPropertyHelper] RuntimeItem is NULL.");
            return false;
        }

        if (string.IsNullOrWhiteSpace(propertyIdOrSubstring))
        {
            Debug.LogError("[ItemPropertyHelper] Property ID string is NULL or EMPTY.");
            return false;
        }

        string search = propertyIdOrSubstring.Trim();
        string searchLower = search.ToLowerInvariant();

        RuntimeProperties propsDict = runtimeItem.Properties;
        if (propsDict == null)
        {
            Debug.LogError($"[ItemPropertyHelper] RuntimeItem '{runtimeItem}' has NULL Properties.");
            return false;
        }

        bool hasContainsMatch = false;
        RuntimeProperty containsMatch = default;
        string containsMatchId = null;

        foreach (KeyValuePair<IdString, RuntimeProperty> entry in propsDict)
        {
            IdString key = entry.Key;
            RuntimeProperty val = entry.Value;

            if (key == null) continue;

            // IdString.String is the canonical string ID for the property
            string idString = key.String;
            if (string.IsNullOrEmpty(idString)) continue;

            string idLower = idString.ToLowerInvariant();

            // 1) Exact match?
            if (idLower == searchLower)
            {
                property = val;
                return true;
            }

            // 2) First "contains" candidate as fallback
            if (!hasContainsMatch && idLower.Contains(searchLower))
            {
                hasContainsMatch = true;
                containsMatch = val;
                containsMatchId = idString;
            }
        }

        // Use "contains" fallback if we have it
        if (hasContainsMatch)
        {
            property = containsMatch;

            Debug.Log(
                $"[ItemPropertyHelper] No exact Item Property ID match for '{propertyIdOrSubstring}', " +
                $"using first 'contains' match: '{containsMatchId}'."
            );
            return true;
        }

        // Nothing matched
        Debug.LogError(
            $"[ItemPropertyHelper] RuntimeItem '{runtimeItem}' does NOT contain any Item Property " +
            $"with ID or substring '{propertyIdOrSubstring}'."
        );
        return false;
    }
}


// ============================================================================
//  USAGE EXAMPLES (COMMENTED REFERENCE)
//  ---------------------------------------------------------------------------
//  This section shows practical, concrete examples of how to use
//  ItemPropertyHelper inside regular MonoBehaviours, GC2 Instructions,
//  Conditions, or other gameplay scripts.
//
//  NOTE: This entire block is commented out, so it will not compile by
//        default. You can copy/paste snippets into your own scripts.
// ============================================================================

/*

// ---------------------------------------------------------------------------
// EXAMPLE 1: Reading a Number property (total) from a RuntimeItem
// ---------------------------------------------------------------------------

using GameCreator.Runtime.Inventory;
using GameCreator.Runtime.Common;
using UnityEngine;

public class Example_ReadDamageFromItem : MonoBehaviour
{
    // Suppose this is a reference to a RuntimeItem in the player's inventory,
    // e.g. a sword that has an Item Property "weapon-damage-base".
    public RuntimeItem runtimeItem;

    // The ID or partial ID of the property we care about.
    // This should normally match the IdString.String of the Property on the Item.
    [SerializeField] private string damagePropertyId = "weapon-damage-base";

    private void Start()
    {
        if (runtimeItem == null)
        {
            Debug.LogWarning($"{nameof(Example_ReadDamageFromItem)}: RuntimeItem is not assigned.");
            return;
        }

        // Option A: Direct Get (returns a value or a default)
        float damageTotal = ItemPropertyHelper.GetItemPropertyNumber(runtimeItem, damagePropertyId);
        Debug.Log($"[Example] Total damage for property '{damagePropertyId}' = {damageTotal}");

        // Option B: TryGet pattern (preferred if you want to know if lookup succeeded)
        if (ItemPropertyHelper.TryGetItemPropertyNumber(runtimeItem, damagePropertyId, out float damage))
        {
            Debug.Log($"[Example] Successfully found damage property. Value = {damage}");
        }
        else
        {
            Debug.LogWarning($"[Example] Could not find damage property with ID or substring '{damagePropertyId}'.");
        }

        // If you only want the base value without attachments:
        float damageBase = ItemPropertyHelper.GetBaseItemPropertyNumber(runtimeItem, damagePropertyId);
        Debug.Log($"[Example] Base damage (no attachments) = {damageBase}");
    }
}

// ---------------------------------------------------------------------------
// EXAMPLE 2: Reading Text, Color and Icon for UI
// ---------------------------------------------------------------------------

using GameCreator.Runtime.Inventory;
using GameCreator.Runtime.Common;
using UnityEngine;
using UnityEngine.UI;         // For Image
using TMPro;                 // For TextMeshProUGUI

public class Example_DisplayRarityFromItem : MonoBehaviour
{
    public RuntimeItem runtimeItem;

    // Property ID that stores rarity info, e.g. "rarity"
    [SerializeField] private string rarityPropertyId = "rarity";

    // Simple UI references
    [SerializeField] private Image rarityIconImage;
    [SerializeField] private Image rarityColorFrame;
    [SerializeField] private TextMeshProUGUI rarityLabel;

    private void Start()
    {
        if (runtimeItem == null)
        {
            Debug.LogWarning($"{nameof(Example_DisplayRarityFromItem)}: RuntimeItem is not assigned.");
            return;
        }

        // 1) Read rarity text
        string rarityText = ItemPropertyHelper.GetItemPropertyText(runtimeItem, rarityPropertyId);
        if (rarityLabel != null)
        {
            rarityLabel.text = string.IsNullOrEmpty(rarityText) ? "Unknown" : rarityText;
        }

        // 2) Read rarity color
        Color rarityColor = ItemPropertyHelper.GetItemPropertyColor(runtimeItem, rarityPropertyId);
        if (rarityColorFrame != null)
        {
            // Apply the color as a tint
            rarityColorFrame.color = rarityColor;
        }

        // 3) Read rarity icon
        Sprite rarityIcon = ItemPropertyHelper.GetItemPropertyIcon(runtimeItem, rarityPropertyId);
        if (rarityIconImage != null)
        {
            rarityIconImage.sprite = rarityIcon;
            rarityIconImage.enabled = (rarityIcon != null);
        }
    }
}

// ---------------------------------------------------------------------------
// EXAMPLE 3: Updating Number and Text properties at runtime
// ---------------------------------------------------------------------------
//
// IMPORTANT:
//  - Only Number and Text are settable on RuntimeProperty.
//  - Color and Icon are read-only mirrors from the Item asset.
//
// This example might represent applying an enchantment, upgrade, or buff
// that modifies properties on a particular RuntimeItem.
// ---------------------------------------------------------------------------

using GameCreator.Runtime.Inventory;
using GameCreator.Runtime.Common;
using UnityEngine;

public class Example_ModifyItemProperties : MonoBehaviour
{
    public RuntimeItem runtimeItem;

    [SerializeField] private string damagePropertyId   = "weapon-damage-base";
    [SerializeField] private string tooltipPropertyId  = "tooltip";

    [SerializeField] private float damageBonus = 10f;
    [TextArea]
    [SerializeField] private string extraTooltipLine = "This weapon has been enchanted with +10 damage.";

    [ContextMenu("Apply Enchantment")]
    private void ApplyEnchantment()
    {
        if (runtimeItem == null)
        {
            Debug.LogWarning($"{nameof(Example_ModifyItemProperties)}: RuntimeItem is not assigned.");
            return;
        }

        // 1) Increase damage Number
        if (ItemPropertyHelper.TryGetBaseItemPropertyNumber(runtimeItem, damagePropertyId, out float currentBaseDamage))
        {
            float newDamage = currentBaseDamage + damageBonus;

            ItemPropertyHelper.SetItemPropertyNumber(runtimeItem, damagePropertyId, newDamage);

            Debug.Log($"[Example] Increased base damage from {currentBaseDamage} to {newDamage} for property '{damagePropertyId}'.");
        }
        else
        {
            Debug.LogWarning($"[Example] Could not find damage property '{damagePropertyId}' to modify.");
        }

        // 2) Append extra text to tooltip
        string existingTooltip = ItemPropertyHelper.GetItemPropertyText(runtimeItem, tooltipPropertyId);
        string newTooltip;

        if (string.IsNullOrWhiteSpace(existingTooltip))
        {
            newTooltip = extraTooltipLine;
        }
        else
        {
            // Append with a line break
            newTooltip = existingTooltip + "\n" + extraTooltipLine;
        }

        ItemPropertyHelper.SetItemPropertyText(runtimeItem, tooltipPropertyId, newTooltip);

        Debug.Log($"[Example] Updated tooltip for property '{tooltipPropertyId}':\n{newTooltip}");
    }
}

// ---------------------------------------------------------------------------
// EXAMPLE 4: Using substring IDs (second-tier lookup)
// ---------------------------------------------------------------------------
//
// This example demonstrates using short / partial IDs when you don’t want to
// type the full IdString every time.
//
// Suppose your Property IDs on the Item are:
//      - "weapon-damage-base"
//      - "weapon-damage-bonus"
//      - "weapon-critical-chance"
//
// Then the string "damage-base" will still find "weapon-damage-base" via the
// second-tier "contains" search.
// ---------------------------------------------------------------------------

using GameCreator.Runtime.Inventory;
using UnityEngine;

public class Example_SubstringLookup : MonoBehaviour
{
    public RuntimeItem runtimeItem;

    private void Start()
    {
        if (runtimeItem == null)
        {
            Debug.LogWarning($"{nameof(Example_SubstringLookup)}: RuntimeItem is not assigned.");
            return;
        }

        // Intentionally using only part of the ID:
        string partialId = "damage-base";

        float damage = ItemPropertyHelper.GetItemPropertyNumber(runtimeItem, partialId);
        Debug.Log($"[Example] Damage value for partial ID '{partialId}' = {damage}");

        // The helper will:
        //   1) Fail to find an exact IdString.String "damage-base"
        //   2) Fall back to the first IdString.String that CONTAINS "damage-base",
        //      e.g. "weapon-damage-base"
    }
}

*/
