// ItemPropertiesBatchTool.cs
//
// Custom editor window for batch-creating and appending Game Creator 2 Inventory
// Item Properties on a single Item asset.
//
// This tool is designed to:
//
// 1. MANUAL LIST MODE:
//    - Enter a comma-separated list of property "names" (e.g. "Strength, Agility, Fire Damage").
//    - Each name is cleaned into a neat TitleCase form.
//    - A lower-case ID string is created from the name, with words separated by '-':
//          "Fire Damage" -> "fire-damage".
//    - Optionally generate both:
//          - A "base" property (e.g. "Strength")
//          - A "percentage" property (e.g. "Strength Percentage")
//      with corresponding IDs and Text values.
//    - Appends new Item Properties *after* any existing ones in the Item.
//
// 2. GC2 STATS/ATTRIBUTES MODE:
//    - Select a folder (plus all subfolders) containing GC2 Attributes and Stats assets.
//    - The tool processes Attributes first, then Stats.
//    - For each Attribute/Stat:
//         - Optionally prefix the NAME with "Attr " or "Stat " when generating IDs,
//           but keep the user-facing Text clean.
//         - Optionally inherit the Color field from the Stat/Attribute into the
//           Item Property Color.
//         - Optionally strip everything before a literal "---" from the NAME before
//           building the ID.
//         - Optionally skip Stats/Attributes whose names contain "xp" or "percentage".
//         - Optionally create both base and percentage Item Properties.
//
// 3. INSPECTOR REFRESH:
//    - After modifying the Item, the tool:
//         - Marks it dirty,
//         - Forces editors to rebuild,
//         - Bounces selection to trigger a rebind,
//      so you see the new Item Properties immediately without having to click away.
//
// 4. QUALITY OF LIFE - SCROLLBARS:
//    - The entire window content is wrapped in a scroll view.
//    - Vertical scrolling is always available when content exceeds the window height.
//    - Horizontal scrolling appears automatically when content is wider than the window.
//
// NOTES:
// - This script only manipulates the *definition* Item (ScriptableObject).
// - Runtime behaviour (RuntimeItem, RuntimeProperty, etc.) continues to use GC2's
//   own internal logic.
// - The tool uses reflection to interact with GC2 internal types (Properties,
//   PropertyGetString) but in a defensive and version-tolerant way.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using GameCreator.Runtime.Common;
using GameCreator.Runtime.Inventory;
using UnityEditor;
using UnityEngine;

// No namespace, to match your current convention. This class must live in an Editor folder.
public class ItemPropertiesBatchTool : EditorWindow
{
    // -------------------------------------------------------------------------
    // GLOBAL VISIBILITY OVERRIDE
    // -------------------------------------------------------------------------
    // This optional override lets you force ALL newly created Item Properties
    // (both Manual and GC2 modes) to share the same Visibility mode, regardless
    // of the per-section "Default Visibility" settings.
    //
    // - None              : Respect the per-section defaults (current behaviour).
    // - AlwaysVisible     : Force properties to always be visible.
    // - Hidden            : Force properties to be completely invisible.
    // - VisibleIfNonZero  : Force properties to only show when Number != 0
    //                       (GC2's HideIfZero behaviour).
    //
    // This keeps backwards compatibility while giving you a simple “Visible /
    // Invisible / Visible if > 0” toggle in the UI.
    private enum GlobalVisibilityOverride
    {
        None,
        AlwaysVisible,
        Hidden,
        VisibleIfNonZero
    }

    [SerializeField]
    private GlobalVisibilityOverride m_VisibilityOverride = GlobalVisibilityOverride.None;

    // -------------------------------------------------------------------------
    // SCROLL VIEW STATE
    // -------------------------------------------------------------------------

    // Scroll position used to wrap the entire window contents in a scroll view.
    // This allows you to scroll vertically (and horizontally if needed) when
    // the content height/width exceeds the available window size.
    [SerializeField] private Vector2 m_ScrollPosition = Vector2.zero;

    // -------------------------------------------------------------------------
    // FIELDS - MANUAL LIST MODE
    // -------------------------------------------------------------------------

    // The Item asset we are editing. This should ideally be a "fresh" Item,
    // but the tool will happily append properties to any existing Item too.
    [SerializeField] private Item m_TargetItem;

    // Raw comma-separated list entered by the designer, e.g.:
    // "Strength,   Agility, Fire damage"
    // We will parse, trim and TitleCase each entry internally.
    [SerializeField, TextArea(3, 6)]
    private string m_ManualPropertyNames = string.Empty;

    // Default visibility mode for newly created Item Properties in Manual mode.
    // Maps directly onto Property.Visibility enum:
    //   AlwaysVisible / HideIfZero / Hidden.
    [SerializeField]
    private Property.Visibility m_DefaultVisibility
        = Property.Visibility.HideIfZero;

    // Should we create a "base" numeric property for each manual name?
    // Example: "Strength" -> Property ID "strength", Text "Strength".
    [SerializeField] private bool m_CreateBaseProperty = true;

    // Should we also create a "percentage" property companion for each manual name?
    // Example: "Strength" -> "Strength Percentage",
    //          Property ID "strength-percentage", Text "Strength Percentage".
    [SerializeField] private bool m_CreatePercentageProperty = false;

    // -------------------------------------------------------------------------
    // FIELDS - GC2 STATS/ATTRIBUTES FOLDER MODE
    // -------------------------------------------------------------------------

    // Folder from which we scan Attributes first, then Stats.
    // This is explicitly a DefaultAsset so the ObjectField in the UI expects a folder
    // (what Unity uses internally to represent folders in the Project window).
    [SerializeField] private DefaultAsset m_StatsFolder;

    // When auto-generating Item Properties from Attributes:
    //  - If enabled, we prefix the NAME used for ID generation with "Attr ",
    //    but DO NOT alter the user-facing Text field.
    // Example:
    //   Attribute named "Vitality" -> NAME "Attr Vitality" -> ID "attr-vitality"
    //   Text = "Vitality"
    [SerializeField] private bool m_PrefixAttrInName = true;

    // Same idea for Stats:
    //  - If enabled, we prefix the NAME used for ID generation with "Stat "
    //    but keep Text as the clean stat name.
    // Example:
    //   Stat "Strength" -> NAME "Stat Strength" -> ID "stat-strength"
    //   Text = "Strength"
    [SerializeField] private bool m_PrefixStatInName = true;

    // Whether to copy the Color from the GC2 Stat/Attribute into the Item Property Color.
    // If disabled, the property Color will remain default white unless changed manually.
    [SerializeField] private bool m_InheritColorFromStats = true;

    // Visibility mode for properties generated from Stats/Attributes.
    [SerializeField]
    private Property.Visibility m_GC2DefaultVisibility
        = Property.Visibility.HideIfZero;

    // For GC2-derived properties, the same "base" and "percentage" semantics as manual.
    [SerializeField] private bool m_GC2CreateBaseProperty = true;
    [SerializeField] private bool m_GC2CreatePercentageProperty = false;

    // If enabled, when generating IDs from GC2 Stats/Attributes, we remove any prefix
    // before a literal "---" (and the dashes) from the NAME used to build the ID.
    // Example:
    //   "Elemental---Fire Damage" -> "Fire Damage" -> ID "fire-damage".
    [SerializeField] private bool m_StripPrefixBeforeTripleDashInIds = false;

    // If enabled, GC2 Attributes/Stats whose (clean) name contains "xp"
    // (case-insensitive) are skipped completely and do NOT generate Item Properties.
    // This is useful to avoid XP/experience stats.
    [SerializeField] private bool m_ExcludeXPStats = true;

    // If enabled, GC2 Attributes/Stats whose (clean) name contains "percentage"
    // (case-insensitive) are also skipped, which is useful if you don't want to
    // auto-generate properties for "percentage" stats or duplicates.
    [SerializeField] private bool m_ExcludePercentageStats = true;

    // -------------------------------------------------------------------------
    // MENU & WINDOW
    // -------------------------------------------------------------------------

    [MenuItem("Game Creator/Inventory/Item Properties Batch Tool")]
    public static void OpenWindow()
    {
        // Create (or focus) the window and give it a descriptive title.
        ItemPropertiesBatchTool window = GetWindow<ItemPropertiesBatchTool>();
        window.titleContent = new GUIContent("Item Properties Tool");
        window.Show();
    }

    // Keep a small serialized "state" so settings are preserved when you
    // close and re-open the window. Unity automatically handles this because
    // our fields are [SerializeField].
    private void OnEnable()
    {
        // Nothing special needed here; presence of [SerializeField] is enough
        // for Unity to deserialize state when the EditorWindow is re-opened.
    }

    // -------------------------------------------------------------------------
    // GUI
    // -------------------------------------------------------------------------

    private void OnGUI()
    {
        // Wrap ALL content in a scroll view so that:
        //  - If the window is shorter than the content, you can scroll vertically.
        //  - If the content is wider than the window (e.g. long help boxes),
        //    Unity will show a horizontal scrollbar as needed.
        //
        // The ExpandWidth/ExpandHeight options ensure the scrollview uses all
        // available window space and becomes the main container.
        m_ScrollPosition = EditorGUILayout.BeginScrollView(
            m_ScrollPosition,
            GUILayout.ExpandWidth(true),
            GUILayout.ExpandHeight(true)
        );

        EditorGUILayout.LabelField("Item Properties Batch Tool", EditorStyles.boldLabel);
        EditorGUILayout.Space();

        DrawTargetItemSection();
        EditorGUILayout.Space();

        // Optional global visibility override, applied to both Manual and GC2 modes
        DrawGlobalVisibilityOverrideSection();
        EditorGUILayout.Space();

        using (new EditorGUILayout.VerticalScope("box"))
        {
            DrawManualPropertiesSection();
        }



        EditorGUILayout.Space();

        using (new EditorGUILayout.VerticalScope("box"))
        {
            DrawGC2StatsAttributesSection();
        }

        // End scroll view after drawing all content.
        EditorGUILayout.EndScrollView();
    }

    // Draws the "Target Item" field at the top and some guidance.
    private void DrawTargetItemSection()
    {
        EditorGUILayout.LabelField("Target Item", EditorStyles.boldLabel);

        EditorGUI.BeginChangeCheck();
        m_TargetItem = (Item)EditorGUILayout.ObjectField(
            new GUIContent("Item Asset",
                "The Game Creator 2 Item ScriptableObject to which new Item Properties will be added."),
            m_TargetItem,
            typeof(Item),
            false
        );
        if (EditorGUI.EndChangeCheck())
        {
            // You might clear other UI state here if desired.
            // For now we just keep manual entries intact.
        }

        if (m_TargetItem == null)
        {
            EditorGUILayout.HelpBox(
                "Please assign an Item asset. " +
                "No changes will be made until a valid Item is selected.",
                MessageType.Info
            );
        }
    }

    // -------------------------------------------------------------------------
    // GLOBAL VISIBILITY OVERRIDE SECTION
    // -------------------------------------------------------------------------
    // This UI lets you optionally force all created Item Properties
    // to share a single Visibility setting, instead of using the
    // per-section defaults.
    private void DrawGlobalVisibilityOverrideSection()
    {
        using (new EditorGUILayout.VerticalScope("box"))
        {
            EditorGUILayout.LabelField("Global Visibility Override", EditorStyles.boldLabel);

            EditorGUILayout.HelpBox(
                "Optional: Force all newly created Item Properties (both Manual List " +
                "and GC2 Stats/Attributes modes) to use a single visibility mode.\n\n" +
                " - None: Use each section's \"Default Visibility\" (current behaviour).\n" +
                " - Always Visible: Properties are always shown.\n" +
                " - Hidden: Properties are never shown in UI.\n" +
                " - Visible if Number > 0: Properties are only visible when Number != 0 " +
                "(this uses GC2's HideIfZero internally).",
                MessageType.None
            );

            m_VisibilityOverride = (GlobalVisibilityOverride)EditorGUILayout.EnumPopup(
                new GUIContent(
                    "Override Mode",
                    "None: Respect per-section visibility settings.\n" +
                    "Always Visible: Force Property.Visibility.AlwaysVisible.\n" +
                    "Hidden: Force Property.Visibility.Hidden.\n" +
                    "Visible if Number > 0: Force Property.Visibility.HideIfZero."
                ),
                m_VisibilityOverride
            );
        }
    }


    // -------------------------------------------------------------------------
    // MANUAL LIST SECTION
    // -------------------------------------------------------------------------

    private void DrawManualPropertiesSection()
    {
        EditorGUILayout.LabelField("Manual Property List", EditorStyles.boldLabel);

        EditorGUILayout.HelpBox(
            "Enter a comma-separated list of property names.\n" +
            "Each entry will be trimmed and converted to TitleCase.\n" +
            "For each name, the tool can create:\n" +
            " - A base property (e.g. \"Strength\")\n" +
            " - A percentage property (e.g. \"Strength Percentage\").\n" +
            "Property IDs are derived by lower-casing the name and replacing spaces with '-'.",
            MessageType.None
        );

        // Multi-line TextArea for the comma-separated list.
        EditorGUILayout.LabelField("Property Names (comma-separated):");
        m_ManualPropertyNames = EditorGUILayout.TextArea(
            m_ManualPropertyNames,
            GUILayout.MinHeight(50)
        );

        EditorGUILayout.Space();

        m_DefaultVisibility = (Property.Visibility)EditorGUILayout.EnumPopup(
            new GUIContent(
                "Default Visibility",
                "Controls how newly-created Item Properties will appear:\n" +
                " - AlwaysVisible: always shown\n" +
                " - HideIfZero: shown only if Number != 0\n" +
                " - Hidden: never shown in UI"
            ),
            m_DefaultVisibility
        );

        EditorGUILayout.Space();

        EditorGUILayout.LabelField("Creation Options", EditorStyles.boldLabel);

        m_CreateBaseProperty = EditorGUILayout.ToggleLeft(
            new GUIContent(
                "Create base properties",
                "If enabled, creates a standard numeric property for each name.\n" +
                "Example: \"Strength\" -> Property ID \"strength\", Text \"Strength\"."
            ),
            m_CreateBaseProperty
        );

        m_CreatePercentageProperty = EditorGUILayout.ToggleLeft(
            new GUIContent(
                "Create percentage properties",
                "If enabled, creates a percentage version for each name.\n" +
                "Example: \"Strength\" -> Property ID \"strength-percentage\", " +
                "Text \"Strength Percentage\"."
            ),
            m_CreatePercentageProperty
        );

        EditorGUILayout.Space();

        using (new EditorGUI.DisabledScope(m_TargetItem == null))
        {
            if (GUILayout.Button(new GUIContent(
                    "Add Properties From Manual List",
                    "Parses the list above and appends new Item Properties to the target Item."
                )))
            {
                AddPropertiesFromManualList();
            }
        }
    }

    // Called when clicking "Add Properties From Manual List".
    private void AddPropertiesFromManualList()
    {
        if (m_TargetItem == null) return;

        // Parse and normalize the list of names.
        List<string> cleanedNames = ParseAndNormalizeNameList(m_ManualPropertyNames);

        if (cleanedNames.Count == 0)
        {
            EditorUtility.DisplayDialog(
                "No Valid Names",
                "No valid property names were found in the manual list. " +
                "Please enter at least one name separated by commas.",
                "OK"
            );
            return;
        }

        // Retrieve the existing property collection from the Item. GC2 uses
        // a TItemList<Property> internally backed by a Property[] array ("m_List").
        // We convert that to a List<Property> for ease of manipulation.
        Properties props = m_TargetItem.Properties;
        List<Property> list = GetInternalPropertiesList(props);
        HashSet<string> existingIds = BuildExistingIdsSet(list);

        Undo.RecordObject(m_TargetItem, "Add Item Properties (Manual List)");

        foreach (string name in cleanedNames)
        {
            // 1) Base property (if enabled).
            if (m_CreateBaseProperty)
            {
                // Build ID from the neat TitleCase name.
                string baseId = GenerateIdFromName(name);

                if (!existingIds.Contains(baseId))
                {
                    // Create a new Property with:
                    //  - ID = baseId
                    //  - Text = "Strength", etc.
                    //  - Color = white
                    //  - Visibility = m_DefaultVisibility
                    Property newProp = CreatePropertyObject(
                        displayName: name,
                        idString: baseId,
                        textValue: name,
                        color: Color.white,
                        visibility: GetEffectiveVisibility(m_DefaultVisibility)
                    );


                    list.Add(newProp);
                    existingIds.Add(baseId);
                }
            }

            // 2) Percentage property (if enabled).
            if (m_CreatePercentageProperty)
            {
                string percentageDisplayName = $"{name} Percentage";
                string percentageId = GenerateIdFromName(percentageDisplayName);

                if (!existingIds.Contains(percentageId))
                {
                    Property newPercentageProp = CreatePropertyObject(
                        displayName: percentageDisplayName,
                        idString: percentageId,
                        textValue: percentageDisplayName,
                        color: Color.white,
                        visibility: GetEffectiveVisibility(m_DefaultVisibility)
                    );


                    list.Add(newPercentageProp);
                    existingIds.Add(percentageId);
                }
            }
        }

        // Push the modified list back into the underlying Properties data structure
        // (as a Property[] array or List<Property>, depending on GC2 internals).
        SetInternalPropertiesList(props, list);

        // Mark Item dirty and refresh Inspector view.
        FinalizeItemChanges(m_TargetItem);
    }

    // -------------------------------------------------------------------------
    // GC2 STATS/ATTRIBUTES SECTION
    // -------------------------------------------------------------------------

    private void DrawGC2StatsAttributesSection()
    {
        EditorGUILayout.LabelField("From GC2 Stats & Attributes Folder", EditorStyles.boldLabel);

        EditorGUILayout.HelpBox(
            "This section scans a folder (and its subfolders) for Game Creator 2\n" +
            "Attributes first, then Stats. For each Attribute/Stat found, the tool\n" +
            "creates one or two Item Properties and appends them to the Item.\n\n" +
            "You can optionally:\n" +
            " - Prefix \"Attr \" or \"Stat \" when generating the NAME used for the Property ID\n" +
            "   (while keeping the Text field clean).\n" +
            " - Strip any prefix before a literal \"---\" when building the ID.\n" +
            " - Skip Stats/Attributes whose names contain \"xp\" or \"percentage\".\n" +
            " - Inherit the Color field from the Stat/Attribute.",
            MessageType.None
        );

        EditorGUI.BeginChangeCheck();
        m_StatsFolder = (DefaultAsset)EditorGUILayout.ObjectField(
            new GUIContent(
                "Stats Folder",
                "Folder to scan for Attributes and Stats (recursively). Drag a Project folder here."
            ),
            m_StatsFolder,
            typeof(DefaultAsset),
            false
        );
        if (EditorGUI.EndChangeCheck())
        {
            // No extra logic; we just keep the reference.
        }

        m_GC2DefaultVisibility = (Property.Visibility)EditorGUILayout.EnumPopup(
            new GUIContent(
                "Default Visibility",
                "Visibility mode for Item Properties generated from Stats/Attributes."
            ),
            m_GC2DefaultVisibility
        );

        EditorGUILayout.Space();

        EditorGUILayout.LabelField("Name Prefix Options", EditorStyles.boldLabel);

        m_PrefixAttrInName = EditorGUILayout.ToggleLeft(
            new GUIContent(
                "Prefix \"Attr \" in NAME for Attributes",
                "If enabled, Attribute names are prefixed with \"Attr \" when generating\n" +
                "the NAME used to build the Property ID (Text remains the clean name)."
            ),
            m_PrefixAttrInName
        );

        m_PrefixStatInName = EditorGUILayout.ToggleLeft(
            new GUIContent(
                "Prefix \"Stat \" in NAME for Stats",
                "If enabled, Stat names are prefixed with \"Stat \" when generating\n" +
                "the NAME used to build the Property ID (Text remains the clean name)."
            ),
            m_PrefixStatInName
        );

        m_StripPrefixBeforeTripleDashInIds = EditorGUILayout.ToggleLeft(
            new GUIContent(
                "Strip prefix before \"---\" for IDs",
                "If enabled, when generating IDs from GC2 Stats/Attributes, any text before\n" +
                "a literal \"---\" (and the dashes themselves) is removed before building the ID.\n" +
                "Example: \"Elemental---Fire Damage\" -> ID \"fire-damage\"."
            ),
            m_StripPrefixBeforeTripleDashInIds
        );

        EditorGUILayout.Space();

        m_InheritColorFromStats = EditorGUILayout.ToggleLeft(
            new GUIContent(
                "Inherit Color from Stat/Attribute",
                "If enabled, the Item Property Color field will copy the Color from the\n" +
                "corresponding Stat or Attribute (if such a Color property exists)."
            ),
            m_InheritColorFromStats
        );

        m_ExcludeXPStats = EditorGUILayout.ToggleLeft(
            new GUIContent(
                "Skip Stats/Attributes containing \"xp\"",
                "If enabled, any GC2 Stat or Attribute whose name contains \"xp\" (case-insensitive)\n" +
                "will be ignored when generating Item Properties (e.g. XP or experience stats)."
            ),
            m_ExcludeXPStats
        );

        m_ExcludePercentageStats = EditorGUILayout.ToggleLeft(
            new GUIContent(
                "Skip Stats/Attributes containing \"percentage\"",
                "If enabled, any GC2 Stat or Attribute whose name contains \"percentage\" (case-insensitive)\n" +
                "will be ignored when generating Item Properties."
            ),
            m_ExcludePercentageStats
        );

        EditorGUILayout.Space();

        EditorGUILayout.LabelField("Creation Options", EditorStyles.boldLabel);

        m_GC2CreateBaseProperty = EditorGUILayout.ToggleLeft(
            new GUIContent(
                "Create base properties",
                "If enabled, creates a base numeric property tied to each Attribute/Stat.\n" +
                "Example (Attribute \"Vitality\"): ID \"attr-vitality\", Text \"Vitality\"."
            ),
            m_GC2CreateBaseProperty
        );

        m_GC2CreatePercentageProperty = EditorGUILayout.ToggleLeft(
            new GUIContent(
                "Create percentage properties",
                "If enabled, creates a percentage companion property.\n" +
                "Example: ID \"attr-vitality-percentage\", Text \"Vitality Percentage\"."
            ),
            m_GC2CreatePercentageProperty
        );

        EditorGUILayout.Space();

        using (new EditorGUI.DisabledScope(m_TargetItem == null || m_StatsFolder == null))
        {
            if (GUILayout.Button(new GUIContent(
                    "Add Properties From GC2 Stats & Attributes",
                    "Scans the folder for Attributes (first) then Stats, and appends\n" +
                    "corresponding Item Properties to the target Item."
                )))
            {
                AddPropertiesFromStatsFolder();
            }
        }
    }

    // Performs the folder scan for Attributes then Stats and appends properties.
    private void AddPropertiesFromStatsFolder()
    {
        if (m_TargetItem == null) return;
        if (m_StatsFolder == null)
        {
            EditorUtility.DisplayDialog(
                "No Folder Selected",
                "Please assign a folder that contains GC2 Attributes/Stats.",
                "OK"
            );
            return;
        }

        string folderPath = AssetDatabase.GetAssetPath(m_StatsFolder);
        if (string.IsNullOrEmpty(folderPath) || !AssetDatabase.IsValidFolder(folderPath))
        {
            EditorUtility.DisplayDialog(
                "Invalid Folder",
                "The selected object is not a valid folder. Please select a folder in the Project view.",
                "OK"
            );
            return;
        }

        Properties props = m_TargetItem.Properties;
        List<Property> list = GetInternalPropertiesList(props);
        HashSet<string> existingIds = BuildExistingIdsSet(list);

        Undo.RecordObject(m_TargetItem, "Add Item Properties (GC2 Stats/Attributes)");

        // ---- 1) Attributes first --------------------------------------------------------------
        string[] attributeGuids = AssetDatabase.FindAssets("t:Attribute", new[] { folderPath });
        foreach (string guid in attributeGuids)
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            ScriptableObject attrAsset = AssetDatabase.LoadAssetAtPath<ScriptableObject>(path);
            if (attrAsset == null) continue;

            AddPropertiesFromSingleStatsAsset(
                list,
                existingIds,
                attrAsset,
                isAttribute: true
            );
        }

        // ---- 2) Stats second ------------------------------------------------------------------
        string[] statGuids = AssetDatabase.FindAssets("t:Stat", new[] { folderPath });
        foreach (string guid in statGuids)
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            ScriptableObject statAsset = AssetDatabase.LoadAssetAtPath<ScriptableObject>(path);
            if (statAsset == null) continue;

            AddPropertiesFromSingleStatsAsset(
                list,
                existingIds,
                statAsset,
                isAttribute: false
            );
        }

        // Push the modified list back into the underlying Properties object.
        SetInternalPropertiesList(props, list);

        // Finalize and refresh Inspector.
        FinalizeItemChanges(m_TargetItem);
    }

    // Helper: adds base/percentage properties for a single Attribute or Stat asset.
    //
    // New behaviour:
    //
    // Asset name example:
    //   "Element_Affinity_Generic_01---True Affinity"
    // or
    //   "Element_Affinity_Generic_01 - True Affinity"
    //
    // We derive a "core" name as follows:
    //   1) If name contains '---', take everything AFTER '---'.
    //   2) Else if name contains " - ", take everything AFTER the last " - ".
    //   3) Else, core name is the full asset name.
    //
    // For the examples above, coreName becomes:
    //   "True Affinity"
    //
    // Then we produce:
    //
    //   Base Item Property:
    //     ID   = "stat-true-affinity"  or "attr-true-affinity"
    //     Text = "True Affinity"
    //
    //   Percentage Item Property (if enabled):
    //     ID   = "stat-true-affinity-percentage"
    //     Text = "True Affinity Percentage"
    //
    // XP / percentage filters still work on the *raw* asset name.
    private void AddPropertiesFromSingleStatsAsset(
        List<Property> list,
        HashSet<string> existingIds,
        ScriptableObject statsAsset,
        bool isAttribute
    )
    {
        // 1) Raw asset name exactly as it appears in the Project window.
        //    Example: "Element_Affinity_Generic_01---True Affinity"
        //    or:      "Element_Affinity_Generic_01 - True Affinity"
        string rawName = statsAsset.name;

        // 2) Filtering for "xp" and "percentage" is based on the raw name
        //    (case-insensitive), so you can still exclude XP / Percentage stats.
        string rawNameLower = rawName.ToLowerInvariant();

        if (m_ExcludeXPStats && rawNameLower.Contains("xp"))
        {
            // Skip XP-related stats/attributes entirely.
            return;
        }

        if (m_ExcludePercentageStats && rawNameLower.Contains("percentage"))
        {
            // Skip "percentage" stats/attributes entirely.
            return;
        }

        // 3) Derive the "core" logical name we actually care about for both
        //    visible Text and ID generation.
        //
        //    Priority:
        //      a) If there's a '---', use everything after it.
        //      b) Else if there's " - ", use everything after the last " - ".
        //      c) Otherwise, use the whole name.
        string coreName = rawName;

        int idxTripleDash = rawName.IndexOf("---", StringComparison.Ordinal);
        if (idxTripleDash >= 0 && idxTripleDash + 3 < rawName.Length)
        {
            // Everything after '---'
            coreName = rawName.Substring(idxTripleDash + 3).Trim();
        }
        else
        {
            // No '---', try " - " (space dash space) as a separator.
            int idxDashSep = rawName.LastIndexOf(" - ", StringComparison.Ordinal);
            if (idxDashSep >= 0 && idxDashSep + 3 < rawName.Length)
            {
                coreName = rawName.Substring(idxDashSep + 3).Trim();
            }
        }

        // 4) Visible Text should be based on the coreName.
        //    Example: "True Affinity"
        string baseText = coreName;

        // 5) Decide on ID prefix for Stats vs Attributes.
        //    We respect your existing toggles:
        //      - If m_PrefixAttrInName is true  -> "attr-"
        //      - If m_PrefixStatInName is true  -> "stat-"
        //      - If toggles are false           -> no prefix.
        string idPrefix = string.Empty;
        if (isAttribute && m_PrefixAttrInName) idPrefix = "attr-";
        if (!isAttribute && m_PrefixStatInName) idPrefix = "stat-";

        // 6) Determine the Color to use, if configured. We use reflection to avoid
        //    a hard dependency on Stats 2 types.
        Color color = Color.white;
        if (m_InheritColorFromStats)
        {
            Color? maybeColor = TryGetColorFromStatsAsset(statsAsset);
            if (maybeColor.HasValue) color = maybeColor.Value;
        }

        // -------------------------------
        // 7) Base property (if enabled)
        // -------------------------------
        if (m_GC2CreateBaseProperty)
        {
            // Build the base ID body from the core name, then prepend the stat/attr prefix.
            //
            // Example:
            //   coreName   = "True Affinity"
            //   baseIdBody = "true-affinity"
            //   idPrefix   = "stat-"
            //   baseId     = "stat-true-affinity"
            string baseIdBody = GenerateIdFromName(coreName);
            string baseId = string.IsNullOrEmpty(idPrefix)
                ? baseIdBody
                : idPrefix + baseIdBody;

            if (!existingIds.Contains(baseId))
            {
                Property newProp = CreatePropertyObject(
                    displayName: coreName,   // descriptive only
                    idString: baseId,        // e.g. "stat-true-affinity"
                    textValue: baseText,     // e.g. "True Affinity"
                    color: color,
                    visibility: GetEffectiveVisibility(m_GC2DefaultVisibility)
                );


                list.Add(newProp);
                existingIds.Add(baseId);
            }
        }

        // -----------------------------------
        // 8) Percentage property (if enabled)
        // -----------------------------------
        if (m_GC2CreatePercentageProperty)
        {
            // For the percentage variant we treat it as "<coreName> Percentage"
            // for ID purposes, and "<baseText> Percentage" for visible Text.
            //
            // Example:
            //   coreName        = "True Affinity"
            //   percIdBody      = GenerateIdFromName("True Affinity Percentage")
            //                   = "true-affinity-percentage"
            //   idPrefix        = "stat-"
            //   percentageId    = "stat-true-affinity-percentage"
            //
            //   percentageText  = "True Affinity Percentage"
            string percLabel = coreName + " Percentage";
            string percIdBody = GenerateIdFromName(percLabel);
            string percentageId = string.IsNullOrEmpty(idPrefix)
                ? percIdBody
                : idPrefix + percIdBody;

            string percentageText = baseText + " Percentage";

            if (!existingIds.Contains(percentageId))
            {
                Property newPercentageProp = CreatePropertyObject(
                    displayName: percLabel,    // descriptive only
                    idString: percentageId,    // e.g. "stat-true-affinity-percentage"
                    textValue: percentageText, // e.g. "True Affinity Percentage"
                    color: color,
                    visibility: GetEffectiveVisibility(m_GC2DefaultVisibility)
                );


                list.Add(newPercentageProp);
                existingIds.Add(percentageId);
            }
        }
    }



    // Attempts to read a "Color" property from a GC2 Stat/Attribute ScriptableObject
    // using reflection. This avoids hard-coding a dependency on Stats 2's types.
    private static Color? TryGetColorFromStatsAsset(ScriptableObject asset)
    {
        Type t = asset.GetType();
        BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        // First, check for a public or non-public property named "Color" of type Color.
        PropertyInfo colorProp = t.GetProperty("Color", flags);
        if (colorProp != null && colorProp.PropertyType == typeof(Color))
        {
            return (Color)colorProp.GetValue(asset);
        }

        // If not found, try a field named "m_Color" (common in GC2 Info/Visual structs).
        FieldInfo colorField = t.GetField("m_Color", flags);
        if (colorField != null && colorField.FieldType == typeof(Color))
        {
            return (Color)colorField.GetValue(asset);
        }

        // Could not find a color.
        return null;
    }

    // -------------------------------------------------------------------------
    // CORE HELPERS - PROPERTY CREATION & MANIPULATION
    // -------------------------------------------------------------------------

    // Parses a comma-separated string into a list of neat TitleCase names.
    // Example:
    //   " strength,AGILITY , fire damage  "
    // becomes:
    //   ["Strength", "Agility", "Fire Damage"].
    private static List<string> ParseAndNormalizeNameList(string rawList)
    {
        List<string> result = new List<string>();
        if (string.IsNullOrWhiteSpace(rawList)) return result;

        string[] parts = rawList.Split(',');
        TextInfo textInfo = CultureInfo.CurrentCulture.TextInfo;

        foreach (string part in parts)
        {
            string trimmed = part.Trim();
            if (string.IsNullOrEmpty(trimmed)) continue;

            // Convert to lower first so TitleCase behaves more predictably.
            string lower = trimmed.ToLowerInvariant();
            string title = textInfo.ToTitleCase(lower);

            result.Add(title);
        }

        return result;
    }

    // Builds a "kebab-case" ID string from a Name, as requested:
    //  - Lower-case
    //  - Words separated by '-'
    //  - Non-alphanumeric characters stripped (except '-')
    //
    // Example:
    //   "Strength"           -> "strength"
    //   "Fire Damage"        -> "fire-damage"
    //   "Attr Vitality %%"   -> "attr-vitality".
    private static string GenerateIdFromName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return string.Empty;

        // Normalize whitespace first.
        string trimmed = name.Trim();
        trimmed = Regex.Replace(trimmed, @"\s+", " ");

        // Lower-case.
        string lower = trimmed.ToLowerInvariant();

        // Replace spaces with '-'.
        string hyphenated = lower.Replace(' ', '-');

        // Strip any character that is not a-z, 0-9 or '-'.
        string cleaned = Regex.Replace(hyphenated, @"[^a-z0-9\-]", string.Empty);

        return cleaned;
    }

    // If configured, removes any prefix before a literal "---" (and the dashes)
    // from a name, for purposes of ID generation.
    // Example:
    //    "Elemental---Fire Damage" -> "Fire Damage".
    private static string MaybeStripPrefixBeforeTripleDash(string name, bool enabled)
    {
        if (!enabled || string.IsNullOrEmpty(name)) return name;

        int idx = name.IndexOf("---", StringComparison.Ordinal);
        if (idx < 0) return name;

        int start = idx + 3;
        if (start >= name.Length) return string.Empty;

        return name.Substring(start).Trim();
    }

    // Retrieves the internal collection of Property entries from the Game Creator 2
    // Properties class. Internally, TItemList<Property> currently stores its items as a
    // Property[] array named "m_List". We don't want to rely on that implementation
    // detail too strongly, so this helper:
    //
    // 1. Uses reflection to read the "m_List" field from the TItemList<Property> base.
    // 2. If it's already a List<Property>, we return that directly.
    // 3. If it's a Property[] array, we wrap it into a new List<Property>.
    // 4. If it's null, we simply return a new empty List<Property>.
    //
    // NOTE: Because we might be wrapping an array into a new List, modifications to the
    // returned List<Property> will NOT automatically propagate back into "m_List".
    // YOU MUST call SetInternalPropertiesList(...) after you've finished modifying the list.
    private static List<Property> GetInternalPropertiesList(Properties properties)
    {
        if (properties == null)
        {
            return new List<Property>();
        }

        // Properties : TItemList<Property>  ->  m_List lives in the base class.
        Type type = typeof(Properties);
        Type baseType = type.BaseType; // TItemList<Property>

        if (baseType == null)
        {
            Debug.LogError("ItemPropertiesBatchTool: Properties has no base type TItemList<Property>.");
            return new List<Property>();
        }

        FieldInfo listField = baseType.GetField(
            "m_List",
            BindingFlags.Instance | BindingFlags.NonPublic
        );

        if (listField == null)
        {
            Debug.LogError("ItemPropertiesBatchTool: Could not find 'm_List' field in TItemList<Property>.");
            return new List<Property>();
        }

        object value = listField.GetValue(properties);

        // CASE 1: m_List is already a List<Property> (not usually the case for GC2, but we support it).
        if (value is List<Property> existingList && existingList != null)
        {
            return existingList;
        }

        // CASE 2: m_List is a Property[] array (this is what GC2 currently uses).
        if (value is Property[] array)
        {
            return new List<Property>(array);
        }

        // CASE 3: m_List is null => just start with an empty list.
        if (value == null)
        {
            return new List<Property>();
        }

        // Any other type is unexpected; we log and return an empty list to avoid crashing.
        Debug.LogError("ItemPropertiesBatchTool: 'm_List' is not a List<Property> or Property[] (unexpected type: " +
                       value.GetType().FullName + ").");
        return new List<Property>();
    }

    // Writes a List<Property> back into the internal "m_List" field of the Properties
    // object. Depending on how TItemList<Property> is implemented, "m_List" may be:
    //
    //  - a Property[] array (GC2's current implementation), or
    //  - a List<Property>.
    //
    // We detect the existing field type and write back appropriately:
    //  - If it's null or a Property[], we assign list.ToArray().
    //  - If it's a List<Property>, we assign the List directly.
    private static void SetInternalPropertiesList(Properties properties, List<Property> list)
    {
        if (properties == null) return;
        if (list == null) list = new List<Property>();

        Type type = typeof(Properties);
        Type baseType = type.BaseType; // TItemList<Property>

        if (baseType == null)
        {
            Debug.LogError("ItemPropertiesBatchTool: Properties has no base type TItemList<Property>.");
            return;
        }

        FieldInfo listField = baseType.GetField(
            "m_List",
            BindingFlags.Instance | BindingFlags.NonPublic
        );

        if (listField == null)
        {
            Debug.LogError("ItemPropertiesBatchTool: Could not find 'm_List' field in TItemList<Property>.");
            return;
        }

        object currentValue = listField.GetValue(properties);

        // If GC2 is using a Property[] array (which it is in your project) or the value
        // is currently null, write back as an array.
        if (currentValue == null || currentValue is Property[])
        {
            listField.SetValue(properties, list.ToArray());
            return;
        }

        // If for some reason it's actually a List<Property>, we can assign directly.
        if (currentValue is List<Property>)
        {
            listField.SetValue(properties, list);
            return;
        }

        // Any other type is unexpected.
        Debug.LogError("ItemPropertiesBatchTool: Cannot assign List<Property> to 'm_List' of unexpected type: " +
                       currentValue.GetType().FullName + ".");
    }

    // Builds a set of existing Property IDs (IdString.String) for duplicate checking.
    private static HashSet<string> BuildExistingIdsSet(List<Property> list)
    {
        HashSet<string> set = new HashSet<string>();
        foreach (Property prop in list)
        {
            if (prop == null) continue;
            if (prop.ID == null) continue;

            string idString = prop.ID.String;
            if (string.IsNullOrEmpty(idString)) continue;

            set.Add(idString);
        }

        return set;
    }


    // -------------------------------------------------------------------------
    // VISIBILITY RESOLUTION HELPER
    // -------------------------------------------------------------------------
    // Given the "local" section default (Manual or GC2), this method applies
    // the global override if one is set. This keeps the rest of the code very
    // simple: we just call GetEffectiveVisibility(...) whenever we are about
    // to create a Property.
    private Property.Visibility GetEffectiveVisibility(Property.Visibility sectionDefault)
    {
        switch (m_VisibilityOverride)
        {
            case GlobalVisibilityOverride.AlwaysVisible:
                // Force all new properties to be always visible in UI
                return Property.Visibility.AlwaysVisible;

            case GlobalVisibilityOverride.Hidden:
                // Force all new properties to be completely invisible in UI
                return Property.Visibility.Hidden;

            case GlobalVisibilityOverride.VisibleIfNonZero:
                // GC2 built-in behaviour: the property is only shown if Number != 0.
                // This corresponds to your request for "visible if Number value over 0".
                return Property.Visibility.HideIfZero;

            case GlobalVisibilityOverride.None:
            default:
                // Respect whatever the section default is (existing behaviour)
                return sectionDefault;
        }
    }



    // Creates a fully-configured Property instance by setting its private fields
    // via reflection. This allows us to populate:
    //
    //  - m_PropertyID (IdString)              -> used as the Item Property ID
    //  - m_Visible (Visibility)               -> AlwaysVisible / HideIfZero / Hidden
    //  - m_Hide (HideElement flags)           -> default None (show Number/Text/Icon)
    //  - m_Icon (Sprite)                      -> left null here
    //  - m_Color (Color)                      -> from parameters (or inherited from Stat/Attr)
    //  - m_Number (float)                     -> default 0
    //  - m_Text (PropertyGetString)           -> a constant string set to textValue
    //
    // The "displayName" is primarily for clarity in ID generation; the actual
    // user-facing Text is "textValue".
    private static Property CreatePropertyObject(
        string displayName,
        string idString,
        string textValue,
        Color color,
        Property.Visibility visibility
    )
    {
        Property prop = new Property();
        Type propType = typeof(Property);
        BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

        // m_PropertyID
        FieldInfo fieldPropertyId = propType.GetField("m_PropertyID", flags);
        if (fieldPropertyId != null)
        {
            fieldPropertyId.SetValue(prop, new IdString(idString));
        }

        // m_Visible
        FieldInfo fieldVisible = propType.GetField("m_Visible", flags);
        if (fieldVisible != null)
        {
            fieldVisible.SetValue(prop, visibility);
        }

        // m_Hide (we default to "show all" = 0)
        FieldInfo fieldHide = propType.GetField("m_Hide", flags);
        if (fieldHide != null)
        {
            fieldHide.SetValue(prop, (Property.HideElement)0);
        }

        // m_Icon is left null (no icon by default)
        FieldInfo fieldIcon = propType.GetField("m_Icon", flags);
        if (fieldIcon != null)
        {
            fieldIcon.SetValue(prop, null);
        }

        // m_Color
        FieldInfo fieldColor = propType.GetField("m_Color", flags);
        if (fieldColor != null)
        {
            fieldColor.SetValue(prop, color);
        }

        // m_Number starts as 0
        FieldInfo fieldNumber = propType.GetField("m_Number", flags);
        if (fieldNumber != null)
        {
            fieldNumber.SetValue(prop, 0f);
        }

        // m_Text (PropertyGetString) - we try to create a constant string property
        // that returns textValue.
        FieldInfo fieldText = propType.GetField("m_Text", flags);
        if (fieldText != null)
        {
            object textProperty = CreateConstantPropertyGetString(textValue);
            fieldText.SetValue(prop, textProperty);
        }

        return prop;
    }

    // Attempts to create a PropertyGetString instance whose internal constant
    // value is 'value'. Because we don't hard-code the internal layout of
    // PropertyGetString, we use reflection with flexible heuristics:
    //
    // 1. Construct PropertyGetString instance.
    // 2. Look for a private field "m_Property" inside it (common GC2 design):
    //      - If it's null, try to create an instance of its type.
    // 3. Inside that object, prefer a private string field called "m_String" or "m_Value".
    //      - If neither exist, fall back to the first private string field we find.
    // 4. As a final fallback, look for ANY private string field directly on PropertyGetString.
    //
    // If we still can't find a string field, we return the instance anyway; the Text
    // can always be edited manually in the Inspector.
    private static object CreateConstantPropertyGetString(string value)
    {
        Type propertyGetStringType = typeof(PropertyGetString);
        BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        // Step 1: create PropertyGetString instance.
        object instance = Activator.CreateInstance(propertyGetStringType);

        // Step 2: try "m_Property" field (typical GC2 pattern).
        FieldInfo propertyField = propertyGetStringType.GetField("m_Property", flags);
        if (propertyField != null)
        {
            object inner = propertyField.GetValue(instance);

            // If the inner property is null, create an instance of its declared type.
            if (inner == null && propertyField.FieldType != null && !propertyField.FieldType.IsAbstract)
            {
                try
                {
                    inner = Activator.CreateInstance(propertyField.FieldType);
                }
                catch
                {
                    // Ignore failures; we will fall back to other options.
                }
            }

            if (inner != null)
            {
                Type innerType = inner.GetType();

                // Try common field names first.
                FieldInfo innerStringField =
                    innerType.GetField("m_String", flags) ??
                    innerType.GetField("m_Value", flags);

                // If neither exist, fall back to the first private string field we find.
                if (innerStringField == null)
                {
                    foreach (FieldInfo fi in innerType.GetFields(flags))
                    {
                        if (fi.FieldType == typeof(string))
                        {
                            innerStringField = fi;
                            break;
                        }
                    }
                }

                if (innerStringField != null && innerStringField.FieldType == typeof(string))
                {
                    innerStringField.SetValue(inner, value);
                    propertyField.SetValue(instance, inner);
                    return instance;
                }
            }
        }

        // Step 4: Fallback: look for any private string field directly on PropertyGetString.
        FieldInfo directStringField =
            propertyGetStringType.GetField("m_String", flags) ??
            propertyGetStringType.GetField("m_Value", flags);

        if (directStringField == null)
        {
            foreach (FieldInfo fi in propertyGetStringType.GetFields(flags))
            {
                if (fi.FieldType == typeof(string))
                {
                    directStringField = fi;
                    break;
                }
            }
        }

        if (directStringField != null && directStringField.FieldType == typeof(string))
        {
            directStringField.SetValue(instance, value);
        }

        return instance;
    }

    // Finalizes modifications to the Item asset:
    //  - Marks the Item dirty so Unity knows it changed.
    //  - Forces the Editor trackers to rebuild and the views to repaint.
    //  - Briefly clears and re-sets the selection to force the Inspector
    //    to rebind its SerializedObject and show the new properties instantly.
    //
    // NOTE: We deliberately DO NOT call AssetDatabase.SaveAssets() here because
    //       some third-party asset postprocessors (e.g., Ninjutsu Factions) may
    //       throw exceptions during SaveAssets. Unity/you can still save assets
    //       manually as usual (Ctrl+S / Cmd+S, File → Save, etc.).
    private static void FinalizeItemChanges(Item item)
    {
        if (item == null) return;

        // Mark ScriptableObject dirty so the change is recognized.
        EditorUtility.SetDirty(item);

        // Force all inspectors to rebuild their serialized data and UI.
        ActiveEditorTracker.sharedTracker.ForceRebuild();
        UnityEditorInternal.InternalEditorUtility.RepaintAllViews();

        // Force the Inspector to rebind by briefly clearing and re-setting selection.
        UnityEngine.Object previousSelection = Selection.activeObject;
        Selection.activeObject = null;
        Selection.activeObject = item;

        // Optionally ping the item in the Project window.
        EditorGUIUtility.PingObject(item);
    }
}
