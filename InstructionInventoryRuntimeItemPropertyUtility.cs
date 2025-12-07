using System;
using System.Threading.Tasks;
using UnityEngine;

// IMPORTANT:
// We import Game Creator common and visual scripting namespaces
// so we can extend the Instruction base class and use PropertyGet/Set types.
// We also bring in Inventory, because RuntimeItem and ItemPropertyHelper live there.
using GameCreator.Runtime.Common;
using GameCreator.Runtime.VisualScripting;
using GameCreator.Runtime.Inventory;
using GameCreator.Runtime.Variables; // For PropertySetNumber, etc.

// ============================================================================
//  InstructionInventoryRuntimeItemPropertyUtility
//  ---------------------------------------------------------------------------
//  This is a custom Game Creator 2 Instruction that acts as a "Swiss army knife"
//  for working with Item Properties on a RuntimeItem, using your ItemPropertyHelper.
//
//  It is structured according to the GC2 Custom Instructions documentation:
//  - Title, Description, Image, Category
//  - Version (for documentation/reference)
//  - Parameter attributes (to show what each serialized field means)
//  - Keywords
//
//  REFERENCE:
//  See "Custom Instructions" docs:
//  https://docs.gamecreator.io/gamecreator/visual-scripting/actions/custom-instructions/
//
//  FUNCTIONALLY:
//
//  1. You choose a RuntimeItem (via PropertyGetRuntimeItem).
//  2. You choose a Mode:
//        • Get  → read a value from an Item Property
//        • Set  → write a value to an Item Property (where allowed)
//  3. If Mode = Get, you choose a Get Value Type:
//        • Number
//        • Text
//        • Color
//        • Icon (Sprite)
//  4. If Mode = Set, you choose a Set Value Type:
//        • Number
//        • Text
//     (We intentionally *do not* provide Color/Icon here, as those are read-only)
//  5. You provide an Item Property ID (or substring).
//     The helper logic will:
//        • Try exact ID match (case-insensitive) first.
//        • If not found, use the first "contains" match (also case-insensitive).
//  6. For GET operations:
//        • Number → stored in PropertySetNumber
//        • Text   → stored in PropertySetString
//        • Color  → stored in PropertySetColor
//        • Icon   → stored in PropertySetSprite
//  7. For SET operations:
//        • Number → read from PropertyGetDecimal, written to Item Property Number.
//        • Text   → read from PropertyGetString, written to Item Property Text.
//
//  NOTES ABOUT RUNTIMEPROPERTY FIELDS:
//
//  - Color and Icon are *read-only* properties at runtime on RuntimeProperty,
//    so we only support GET for them, not SET.
//  - Number and Text are writable at runtime via ItemPropertyHelper.
//  - For Number, ItemPropertyHelper uses RuntimeProperty.GetTotalNumber(runtimeItem),
//    meaning you get the effective total including attachments.
//
//  This Instruction is explicitly heavily commented so you can reuse it later
//  as a reference for how to properly access RuntimeItem Item Properties.
//
// ============================================================================

[Title("Runtime Item Property Utility")]
[Description("Gets or Sets Number, Text, Color or Icon fields of a Runtime Item's Item Property using ItemPropertyHelper.")]

[Image(typeof(IconProperty), ColorTheme.Type.Yellow)]
[Category("Inventory/Runtime Item/Property Utility")]

// Version information for documentation purposes (major, minor, patch).
// If your GC2 version does not support [Version], you can comment this out.
[Version(1, 0, 0)]

// Parameter attributes describe the *conceptual* parameters of the Instruction.
// These show up in the online documentation generation tools and help explain intent.
[Parameter("Runtime Item", "The Runtime Item whose Item Property will be read or written.")]
[Parameter("Mode", "Whether to Get or Set a value from the Item Property.")]
[Parameter("Value Type", "Which Item Property field to access (Number, Text, Color, Icon for Get; Number, Text for Set).")]
[Parameter("Property ID", "The exact ID or substring used to locate the Item Property on the Runtime Item.")]
[Keywords("Item", "Property", "Runtime", "Inventory", "Number", "Text", "Color", "Icon", "GC2")]

[Serializable]
public class InstructionInventoryRuntimeItemPropertyUtility : Instruction
{
    // ------------------------------------------------------------------------
    //  INTERNAL ENUMS
    // ------------------------------------------------------------------------

    /// <summary>
    /// Whether this Instruction will GET a value from an Item Property
    /// or SET a value on an Item Property.
    /// </summary>
    private enum PropertyAccessMode
    {
        Get,
        Set
    }

    /// <summary>
    /// Value types available when in GET mode.
    ///
    /// We can safely include all four:
    /// - Number  : numeric item property
    /// - Text    : string item property
    /// - Color   : Color item property (read-only in GC2)
    /// - Icon    : Sprite item property (read-only in GC2)
    /// </summary>
    private enum GetValueType
    {
        Number,
        Text,
        Color,
        Icon
    }

    /// <summary>
    /// Value types available when in SET mode.
    ///
    /// IMPORTANT:
    /// - GC2 RuntimeProperty.Color and RuntimeProperty.Icon are read-only,
    ///   so we DO NOT include them here.
    /// - This ensures the "Set" dropdown *never* shows Color/Icon options.
    /// </summary>
    private enum SetValueType
    {
        Number,
        Text
    }

    // ------------------------------------------------------------------------
    //  SERIALIZED FIELDS: RUNTIME ITEM
    // ------------------------------------------------------------------------

    [Header("Runtime Item")]
    [Tooltip("The Runtime Item whose Item Property you want to Get or Set.\n" +
             "You can drag a Runtime Item source here or use variables/other properties.")]
    [SerializeField]
    private PropertyGetRuntimeItem m_RuntimeItem = new PropertyGetRuntimeItem();

    // ------------------------------------------------------------------------
    //  SERIALIZED FIELDS: MODE & VALUE-TYPE
    // ------------------------------------------------------------------------

    [Header("Mode & Property Selection")]
    [Tooltip("Whether this Instruction should GET a value from the Item Property or SET a new value on it.")]
    [SerializeField]
    private PropertyAccessMode m_Mode = PropertyAccessMode.Get;

    [Tooltip("For GET: which Item Property field should be read.\n" +
             "Options: Number, Text, Color, Icon.\n\n" +
             "Note: This is only used when Mode = Get.")]
    [SerializeField]
    private GetValueType m_GetValueType = GetValueType.Number;

    [Tooltip("For SET: which Item Property field should be written.\n" +
             "Options: Number, Text. (Color and Icon are read-only in GC2.)\n\n" +
             "Note: This is only used when Mode = Set.")]
    [SerializeField]
    private SetValueType m_SetValueType = SetValueType.Number;

    [Tooltip("The Item Property ID or substring used to find the desired property.\n\n" +
             "Search order:\n" +
             "1) Exact match against the property's IdString (case-insensitive).\n" +
             "2) If not found, the first 'contains' match (also case-insensitive).\n\n" +
             "Examples: 'weapon-damage-base', 'rarity', 'tooltip', or just 'damage'.")]
    [SerializeField]
    private string m_PropertyId = "property-id-here";

    // ------------------------------------------------------------------------
    //  SERIALIZED FIELDS: GET TARGETS (OUTPUTS)
    // ------------------------------------------------------------------------
    //
    //  These are the "Set" properties where we store results when Mode = Get.
    //  They mirror the style of standard GC2 instructions such as:
    //  - InstructionArithmeticSetNumber (PropertySetNumber)
    //  - InstructionTextSetString      (PropertySetString)
    //  - InstructionShadingSetColor    (PropertySetColor)
    //
    //  For Icon, we use PropertySetSprite.
    //
    // ------------------------------------------------------------------------

    [Header("Get → Store Result In")]

    [Tooltip("Where to store the Number result when Mode = Get and Get Value Type = Number.\n" +
             "For example, a Global/Local Number variable or any other PropertySetNumber target.")]
    [SerializeField]
    private PropertySetNumber m_SetNumberResult = SetNumberGlobalName.Create;

    [Tooltip("Where to store the Text result when Mode = Get and Get Value Type = Text.\n" +
             "For example, a Global/Local String variable or any other PropertySetString target.")]
    [SerializeField]
    private PropertySetString m_SetTextResult = new PropertySetString();

    [Tooltip("Where to store the Color result when Mode = Get and Get Value Type = Color.\n" +
             "For example, a Color variable or any other PropertySetColor target.")]
    [SerializeField]
    private PropertySetColor m_SetColorResult = new PropertySetColor();

    [Tooltip("Where to store the Icon (Sprite) result when Mode = Get and Get Value Type = Icon.\n" +
             "For example, a Sprite variable or any other PropertySetSprite target.")]
    [SerializeField]
    private PropertySetSprite m_SetIconResult = new PropertySetSprite();

    // ------------------------------------------------------------------------
    //  SERIALIZED FIELDS: SET SOURCES (INPUTS)
    // ------------------------------------------------------------------------
    //
    //  These inputs are only used when Mode = Set.
    //  They tell the Instruction what values to write into the Item Property.
    //
    //  - For Numbers, we use PropertyGetDecimal (same as InstructionArithmeticSetNumber).
    //  - For Text,   we use PropertyGetString (same as InstructionTextSetString).
    //
    // ------------------------------------------------------------------------

    [Header("Set ← Read Value From")]

    [Tooltip("The numeric value to set when Mode = Set and Set Value Type = Number.\n" +
             "This can be a constant, a variable, or any other PropertyGetDecimal source.")]
    [SerializeField]
    private PropertyGetDecimal m_GetNumberValue = new PropertyGetDecimal();

    [Tooltip("The text value to set when Mode = Set and Set Value Type = Text.\n" +
             "This can be a constant, a variable, or any other PropertyGetString source.")]
    [SerializeField]
    private PropertyGetString m_GetTextValue = new PropertyGetString();

    // ------------------------------------------------------------------------
    //  PROPERTIES: TITLE
    // ------------------------------------------------------------------------
    //
    //  The Title property determines how the Instruction appears in the
    //  Actions list UI. We construct a nice concise summary:
    //
    //      "Runtime Item Property Get (Number) on {RuntimeItem}"
    //      "Runtime Item Property Set (Text) on {RuntimeItem}"
    //
    // ------------------------------------------------------------------------

    public override string Title
    {
        get
        {
            // Label for the RuntimeItem source (Self, Target, variable, etc.)
            string itemLabel = this.m_RuntimeItem.ToString();

            // Mode label ("Get" or "Set").
            string modeLabel = this.m_Mode.ToString();

            // Value type label depends on which mode we're in.
            string typeLabel = this.m_Mode == PropertyAccessMode.Get
                ? this.m_GetValueType.ToString()
                : this.m_SetValueType.ToString();

            return $"Runtime Item Property {modeLabel} ({typeLabel}) on {itemLabel}";
        }
    }

    // ------------------------------------------------------------------------
    //  MAIN EXECUTION: Run
    // ------------------------------------------------------------------------
    //
    //  This is the method GC2 calls when the Instruction is executed in an
    //  Actions list.
    //
    //  Args args:
    //      Provides context such as Self, Target, etc.
    //
    //  We resolve:
    //      1) The RuntimeItem to operate on.
    //      2) Branch based on Mode (Get vs Set).
    //
    // ------------------------------------------------------------------------

    protected override Task Run(Args args)
    {
        // 1) Resolve the RuntimeItem from the PropertyGetRuntimeItem.
        RuntimeItem runtimeItem = this.m_RuntimeItem.Get(args);
        if (runtimeItem == null)
        {
            Debug.LogWarning("[InstructionInventoryRuntimeItemPropertyUtility] " +
                             "RuntimeItem is NULL. Aborting.");
            return DefaultResult;
        }

        // 2) Decide whether to Get or Set.
        switch (this.m_Mode)
        {
            case PropertyAccessMode.Get:
                this.RunGet(args, runtimeItem);
                break;

            case PropertyAccessMode.Set:
                this.RunSet(args, runtimeItem);
                break;

            default:
                Debug.LogWarning("[InstructionInventoryRuntimeItemPropertyUtility] " +
                                 $"Unsupported Mode: {this.m_Mode}");
                break;
        }

        return DefaultResult;
    }

    // ------------------------------------------------------------------------
    //  INTERNAL: GET LOGIC
    // ------------------------------------------------------------------------

    /// <summary>
    /// Handles all GET operations: reading values from an Item Property and
    /// storing them into GC2 properties/variables.
    /// </summary>
    private void RunGet(Args args, RuntimeItem runtimeItem)
    {
        if (string.IsNullOrWhiteSpace(this.m_PropertyId))
        {
            Debug.LogWarning("[InstructionInventoryRuntimeItemPropertyUtility] " +
                             "Property ID string is NULL or EMPTY in GET mode.");
            return;
        }

        switch (this.m_GetValueType)
        {
            case GetValueType.Number:
                this.GetNumber(args, runtimeItem);
                break;

            case GetValueType.Text:
                this.GetText(args, runtimeItem);
                break;

            case GetValueType.Color:
                this.GetColor(args, runtimeItem);
                break;

            case GetValueType.Icon:
                this.GetIcon(args, runtimeItem);
                break;

            default:
                Debug.LogWarning("[InstructionInventoryRuntimeItemPropertyUtility] " +
                                 $"Unsupported GetValueType: {this.m_GetValueType}");
                break;
        }
    }

    // -- GET: NUMBER ---------------------------------------------------------

    /// <summary>
    /// Reads the Item Property Number (effective total) via ItemPropertyHelper
    /// and stores it into m_SetNumberResult.
    /// </summary>
    private void GetNumber(Args args, RuntimeItem runtimeItem)
    {
        // ItemPropertyHelper returns a float representing the effective total
        // number for the requested property.
        float value = ItemPropertyHelper.GetItemPropertyNumber(runtimeItem, this.m_PropertyId);

        // PropertySetNumber expects a double; we cast accordingly.
        double decimalValue = value;

        this.m_SetNumberResult.Set(decimalValue, args);
    }

    // -- GET: TEXT -----------------------------------------------------------

    /// <summary>
    /// Reads the Item Property Text via ItemPropertyHelper and stores it
    /// into m_SetTextResult.
    /// </summary>
    private void GetText(Args args, RuntimeItem runtimeItem)
    {
        string text = ItemPropertyHelper.GetItemPropertyText(runtimeItem, this.m_PropertyId);

        if (text == null) text = string.Empty;
        this.m_SetTextResult.Set(text, args);
    }

    // -- GET: COLOR ----------------------------------------------------------

    /// <summary>
    /// Reads the Item Property Color via ItemPropertyHelper and stores it
    /// into m_SetColorResult.
    /// </summary>
    private void GetColor(Args args, RuntimeItem runtimeItem)
    {
        Color color = ItemPropertyHelper.GetItemPropertyColor(runtimeItem, this.m_PropertyId);
        this.m_SetColorResult.Set(color, args);
    }

    // -- GET: ICON (SPRITE) --------------------------------------------------

    /// <summary>
    /// Reads the Item Property Icon (Sprite) via ItemPropertyHelper and
    /// stores it into m_SetIconResult.
    /// </summary>
    private void GetIcon(Args args, RuntimeItem runtimeItem)
    {
        Sprite icon = ItemPropertyHelper.GetItemPropertyIcon(runtimeItem, this.m_PropertyId);
        this.m_SetIconResult.Set(icon, args);
    }

    // ------------------------------------------------------------------------
    //  INTERNAL: SET LOGIC
    // ------------------------------------------------------------------------

    /// <summary>
    /// Handles all SET operations: writing values into the Item Property.
    ///
    /// NOTE:
    ///     - Only Number and Text are writable at runtime.
    ///     - Color and Icon are read-only, which is why they are not exposed
    ///       in the SetValueType enum.
    /// </summary>
    private void RunSet(Args args, RuntimeItem runtimeItem)
    {
        if (string.IsNullOrWhiteSpace(this.m_PropertyId))
        {
            Debug.LogWarning("[InstructionInventoryRuntimeItemPropertyUtility] " +
                             "Property ID string is NULL or EMPTY in SET mode.");
            return;
        }

        switch (this.m_SetValueType)
        {
            case SetValueType.Number:
                this.SetNumber(args, runtimeItem);
                break;

            case SetValueType.Text:
                this.SetText(args, runtimeItem);
                break;

            default:
                Debug.LogWarning("[InstructionInventoryRuntimeItemPropertyUtility] " +
                                 $"Unsupported SetValueType: {this.m_SetValueType}");
                break;
        }
    }

    // -- SET: NUMBER ---------------------------------------------------------

    /// <summary>
    /// Reads a number from m_GetNumberValue and writes it into the Item Property
    /// Number field via ItemPropertyHelper.
    /// </summary>
    private void SetNumber(Args args, RuntimeItem runtimeItem)
    {
        // PropertyGetDecimal returns a double (as in GC2 numeric instructions).
        double decimalValue = this.m_GetNumberValue.Get(args);

        // ItemPropertyHelper expects a float, so we cast.
        float floatValue = (float)decimalValue;

        ItemPropertyHelper.SetItemPropertyNumber(runtimeItem, this.m_PropertyId, floatValue);
    }

    // -- SET: TEXT -----------------------------------------------------------

    /// <summary>
    /// Reads a string from m_GetTextValue and writes it into the Item Property
    /// Text field via ItemPropertyHelper.
    /// </summary>
    private void SetText(Args args, RuntimeItem runtimeItem)
    {
        string newText = this.m_GetTextValue.Get(args) ?? string.Empty;
        ItemPropertyHelper.SetItemPropertyText(runtimeItem, this.m_PropertyId, newText);
    }
}


// ============================================================================
//  USAGE EXAMPLES — HOW THIS INSTRUCTION IS USED IN GAME CREATOR 2
//  ---------------------------------------------------------------------------
//  These are *not* part of the compiled script. They are examples for designers
//  (and your future self) showing the typical ways to use the Instruction.
//
//  You can paste this entire block below the Instruction class, or keep it in
//  a separate cheatsheet file. It will not interfere with compilation.
//
// ============================================================================

/*

// ============================================================================
// EXAMPLE 1 — GET AN ITEM PROPERTY NUMBER INTO A LOCAL VARIABLE
// ============================================================================
//
//  Goal:
//      Read the Item Property "weapon-damage-base" from a RuntimeItem and
//      store the resulting number into a numeric variable.
//
//  Action Setup in GC2:
//
//      Instruction: Runtime Item Property Utility
//          Mode: Get
//          Get Value Type: Number
//          Runtime Item:  (whatever your item source is — inventory slot,
//                          variable, or custom reference)
//          Property ID: "weapon-damage-base"
//
//          Get → Store Result In:
//              Number Result → Local Variable: DamageValue
//
//  After the action runs:
//      DamageValue = the effective numeric damage value (including attachments).
//
// ============================================================================


// ============================================================================
// EXAMPLE 2 — SHOW ITEM RARITY (TEXT + COLOR + ICON) IN UI
// ============================================================================
//
//  You can chain 3 of these Instructions to populate UI elements:
//
//  1) GET Text → store into a String variable used by TextMeshPro.
//  2) GET Color → store into a Color variable used by a UI frame.
//  3) GET Icon (Sprite) → store into a Sprite variable used by an <Image>.
//
//  Action 1:
//      Mode: Get
//      Get Value Type: Text
//      Property ID: "rarity"
//      Text Result → Global Variable: ItemRarityName
//
//  Action 2:
//      Mode: Get
//      Get Value Type: Color
//      Property ID: "rarity"
//      Color Result → Global Variable: ItemRarityColor
//
//  Action 3:
//      Mode: Get
//      Get Value Type: Icon
//      Property ID: "rarity"
//      Icon Result → Global Variable: ItemRarityIcon
//
//  Then your UI can read:
//      - {ItemRarityName}
//      - {ItemRarityColor}
//      - {ItemRarityIcon}
//
// ============================================================================


// ============================================================================
// EXAMPLE 3 — SET A NUMBER PROPERTY (E.G., APPLY +5 BONUS)
// ============================================================================
//
//  Suppose you want to increase an item's "upgrade-level" property by 1.
//
//  You would typically:
//
//      (A) GET its current number into a variable.
//      (B) Add 1 using standard GC2 Set Number / Arithmetic Actions.
//      (C) SET that new value back to the Item Property.
//
//  Action A:
//      Mode: Get
//      Get Value Type: Number
//      Property ID: "upgrade-level"
//      Number Result → Local Variable: UpgradeLevel
//
//  Action B:
//      Set Number (GC2 built-in):
//          Local Variable: UpgradeLevel = UpgradeLevel + 1
//
//  Action C:
//      Mode: Set
//      Set Value Type: Number
//      Property ID: "upgrade-level"
//      Set ← Read From Number → Local Variable: UpgradeLevel
//
//  Result:
//      RuntimeProperty.Number for "upgrade-level" updated to the new value.
//
// ============================================================================


// ============================================================================
// EXAMPLE 4 — SET A TEXT PROPERTY (APPEND EXTRA DESCRIPTION)
// ============================================================================
//
//  Suppose an item gains a new enchantment and you want to append "+10 Fire"
//  to the "tooltip" property.
//
//  You might:
//
//      (A) GET existing tooltip text.
//      (B) Modify string (Concatenate Action or local variable).
//      (C) SET new string back to the Item Property.
//
//  Action A:
//      Mode: Get
//      Get Value Type: Text
//      Property ID: "tooltip"
//      Text Result → Local Variable: TooltipText
//
//  Action B:
//      Set String (GC2 built-in):
//          TooltipText = TooltipText + "\n+10 Fire"
//
//  Action C:
//      Mode: Set
//      Set Value Type: Text
//      Property ID: "tooltip"
//      Set ← Read From Text → Local Variable: TooltipText
//
//  Result:
//      RuntimeProperty.Text updated with appended enchantment text.
//
// ============================================================================


// ============================================================================
// EXAMPLE 5 — USING SUBSTRING PROPERTY IDs FOR QUICK LOOKUPS
// ============================================================================
//
//  Your item property IDs might be long:
//
//      "armor-physical-reduction"
//      "armor-fire-reduction"
//      "armor-cold-reduction"
//
//  You can configure this Instruction with:
//
//      Property ID: "fire"
//
//  And the helper will:
//      (1) Try exact match "fire" (fails)
//      (2) Match the first ID whose IdString contains "fire" → "armor-fire-reduction"
//
//  This is extremely convenient for prototyping, debugging, or data-heavy systems.
//
// ============================================================================


*/
