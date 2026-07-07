using System;
using System.Collections.Generic;
using System.Linq;

namespace UIProbe
{
    [Serializable]
    public class ItemIconComparisonRule
    {
        public string name = "Atlas_Item";
        public string baseFolder = "Assets/UI/UITexture/Atlas/Atlas_Item";
        public string lowFolder = "Assets/UI/UITexture/Atlas/Atlas_Item_Low";
        public string lowFileSuffix = "_Low";
        public bool includeSubfolders = false;
        public bool enabled = true;
    }

    [Serializable]
    public class ItemIconTableSource
    {
        public string path = "Assets/Document/Item.xlsx";
        public string iconPathColumn = "ICON路径";
    }

    [Serializable]
    public class ItemIconValidatorConfig
    {
        public string tablePath = "Assets/Document/Item";
        public List<string> tablePaths = new List<string>();
        public List<ItemIconTableSource> tableSources = new List<ItemIconTableSource>();
        public bool includeTableSubfolders = false;
        public string iconPathColumn = "ICON路径";
        public string itemIdColumn = "道具ID";
        public string itemNameColumn = "道具名称";
        public bool firstRowIsHeader = true;
        public bool compareByFileName = true;
        public string imageExtensions = "png,jpg,jpeg,tga,psd";
        public bool warnAssetOnlyRows = true;
        public bool autoExportTableOnlyRows = true;
        public bool showDialogOnTableOnlyRows = true;
        public bool hasInitializedDefaultRules = false;
        public List<ItemIconComparisonRule> comparisonRules = new List<ItemIconComparisonRule>();

        public string lastScanTime = "";
        public string lastScanTablePath = "";
        public long lastScanTableWriteTicks = 0L;
        public string lastScanRuleSignature = "";
        public bool lastScanHadErrors = false;
    }

    internal enum ItemIconIssueSeverity
    {
        Info,
        Warning,
        Error
    }

    internal enum ItemIconIssueType
    {
        MissingTable,
        MissingIconColumn,
        NoComparisonRule,
        MissingBaseFolder,
        MissingLowFolder,
        TableOnly,
        MissingBaseImage,
        MissingLowImage,
        AssetOnly,
        DuplicateTableKey
    }

    internal sealed class ItemIconTableEntry
    {
        public string TablePath;
        public string TableName;
        public int RowNumber;
        public string IconPathColumn;
        public string IconPath;
        public string ItemId;
        public string ItemName;
        public string Key;
        public List<string> OriginalRow = new List<string>();
    }

    internal sealed class ItemIconFileEntry
    {
        public string Key;
        public string AssetPath;
        public string AbsolutePath;
        public string FileName;
        public string RuleName;
    }

    internal sealed class ItemIconRuleScan
    {
        public ItemIconComparisonRule Rule;
        public Dictionary<string, List<ItemIconFileEntry>> BaseImages = new Dictionary<string, List<ItemIconFileEntry>>();
        public Dictionary<string, List<ItemIconFileEntry>> LowImages = new Dictionary<string, List<ItemIconFileEntry>>();
    }

    internal sealed class ItemIconIssue
    {
        public ItemIconIssueType Type;
        public ItemIconIssueSeverity Severity;
        public string Message;
        public string RuleName;
        public string Key;
        public string AssetPath;
        public ItemIconTableEntry TableEntry;
    }

    internal sealed class ItemIconValidationResult
    {
        public DateTime ScanTime;
        public string TablePath;
        public long TableSourceTicks;
        public string ExportedTableOnlyPath;
        public string ErrorMessage;
        public List<string> TableFiles = new List<string>();
        public List<string> TableHeaders = new List<string>();
        public List<ItemIconTableEntry> TableEntries = new List<ItemIconTableEntry>();
        public List<ItemIconRuleScan> RuleScans = new List<ItemIconRuleScan>();
        public List<ItemIconIssue> Issues = new List<ItemIconIssue>();

        public bool HasErrors => Issues.Any(x => x.Severity == ItemIconIssueSeverity.Error);
        public int ErrorCount => Issues.Count(x => x.Severity == ItemIconIssueSeverity.Error);
        public int WarningCount => Issues.Count(x => x.Severity == ItemIconIssueSeverity.Warning);
        public int TableOnlyCount => Issues.Count(x => x.Type == ItemIconIssueType.TableOnly);
        public int AssetOnlyCount => Issues.Count(x => x.Type == ItemIconIssueType.AssetOnly);
        public int BaseImageCount => RuleScans.Sum(x => x.BaseImages.Sum(k => k.Value.Count));
        public int LowImageCount => RuleScans.Sum(x => x.LowImages.Sum(k => k.Value.Count));
    }
}
