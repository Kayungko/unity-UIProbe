using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace UIProbe
{
    internal sealed class ItemIconValidatorPathContext
    {
        public string DataPath;
        public string ProjectRoot;
    }

    internal sealed class ItemIconResolvedTableSource
    {
        public ItemIconTableSource Source;
        public string FullPath;
    }

    internal static class ItemIconValidator
    {
        private const string DefaultBaseFolder = "Assets/UI/UITexture/Atlas/Atlas_Item";
        private const string DefaultLowFolder = "Assets/UI/UITexture/Atlas/Atlas_Item_Low";
        private const string DefaultItemTablePath = "Assets/Document/Item.xlsx";
        private const string DefaultItemIconColumn = "ICON路径";
        private const string DefaultEquipmentTablePath = "Assets/Document/ItemEquipment.xlsx";
        private const string DefaultEquipmentIconColumn = "sMiniIcons";
        private static readonly string[] SupportedTableExtensions = { ".csv", ".tsv", ".xlsx" };

        [ThreadStatic]
        private static ItemIconValidatorPathContext activePathContext;

        public static ItemIconValidatorPathContext CreatePathContext(string dataPath)
        {
            string normalizedDataPath = (dataPath ?? "").Replace('\\', '/').TrimEnd('/');
            string projectRoot = "";
            if (!string.IsNullOrEmpty(normalizedDataPath))
            {
                DirectoryInfo parent = Directory.GetParent(normalizedDataPath);
                if (parent != null)
                    projectRoot = parent.FullName.Replace('\\', '/');
            }

            return new ItemIconValidatorPathContext
            {
                DataPath = normalizedDataPath,
                ProjectRoot = projectRoot
            };
        }

        public static void EnsureDefaults(ItemIconValidatorConfig config)
        {
            if (config == null) return;

            if (string.IsNullOrEmpty(config.tablePath))
                config.tablePath = DefaultItemTablePath;
            if (config.tablePaths == null)
                config.tablePaths = new List<string>();
            if (config.tablePaths.Count == 0)
            {
                config.tablePaths.Add(config.tablePath);
            }
            else
            {
                string firstPath = config.tablePaths.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
                if (string.IsNullOrEmpty(firstPath))
                {
                    firstPath = "Assets/Document/Item";
                    config.tablePaths.Add(firstPath);
                }
                config.tablePath = firstPath;
            }
            if (string.IsNullOrEmpty(config.iconPathColumn))
                config.iconPathColumn = DefaultItemIconColumn;
            EnsureTableSources(config);
            if (string.IsNullOrEmpty(config.itemIdColumn))
                config.itemIdColumn = "道具ID";
            if (string.IsNullOrEmpty(config.itemNameColumn))
                config.itemNameColumn = "道具名称";
            if (string.IsNullOrEmpty(config.imageExtensions))
                config.imageExtensions = "png,jpg,jpeg,tga,psd";
            if (config.comparisonRules == null)
                config.comparisonRules = new List<ItemIconComparisonRule>();
            foreach (ItemIconComparisonRule rule in config.comparisonRules)
            {
                if (rule != null && string.IsNullOrEmpty(rule.lowFileSuffix))
                    rule.lowFileSuffix = "_Low";
            }
            if (!config.hasInitializedDefaultRules)
            {
                if (config.comparisonRules.Count == 0)
                {
                    config.comparisonRules.Add(new ItemIconComparisonRule
                    {
                        name = "Atlas_Item",
                        baseFolder = DefaultBaseFolder,
                        lowFolder = DefaultLowFolder,
                        lowFileSuffix = "_Low",
                        includeSubfolders = false,
                        enabled = true
                    });
                }
                config.hasInitializedDefaultRules = true;
            }
        }

        public static void AddDefaultTableSources(ItemIconValidatorConfig config)
        {
            if (config == null) return;
            if (config.tableSources == null)
                config.tableSources = new List<ItemIconTableSource>();

            AddOrUpdateTableSource(config, DefaultItemTablePath, DefaultItemIconColumn);
            AddOrUpdateTableSource(config, DefaultEquipmentTablePath, DefaultEquipmentIconColumn);
            SyncLegacyTablePaths(config);
        }

        private static void EnsureTableSources(ItemIconValidatorConfig config)
        {
            if (config.tableSources == null)
                config.tableSources = new List<ItemIconTableSource>();

            if (config.tableSources.Count == 0)
            {
                List<string> legacyPaths = new List<string>();
                if (config.tablePaths != null)
                    legacyPaths.AddRange(config.tablePaths.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()));
                if (legacyPaths.Count == 0 && !string.IsNullOrWhiteSpace(config.tablePath))
                    legacyPaths.Add(config.tablePath.Trim());

                if (legacyPaths.Count == 0 || IsDefaultItemTablePathOnly(legacyPaths))
                {
                    config.tableSources.Add(new ItemIconTableSource
                    {
                        path = DefaultItemTablePath,
                        iconPathColumn = DefaultItemIconColumn
                    });
                    config.tableSources.Add(new ItemIconTableSource
                    {
                        path = DefaultEquipmentTablePath,
                        iconPathColumn = DefaultEquipmentIconColumn
                    });
                }
                else
                {
                    foreach (string legacyPath in legacyPaths)
                    {
                        config.tableSources.Add(new ItemIconTableSource
                        {
                            path = legacyPath,
                            iconPathColumn = config.iconPathColumn
                        });
                    }
                }
            }

            foreach (ItemIconTableSource source in config.tableSources)
            {
                if (source == null) continue;
                if (string.IsNullOrWhiteSpace(source.iconPathColumn))
                    source.iconPathColumn = config.iconPathColumn;
            }

            SyncLegacyTablePaths(config);
        }

        private static void AddOrUpdateTableSource(ItemIconValidatorConfig config, string path, string iconPathColumn)
        {
            ItemIconTableSource source = config.tableSources.FirstOrDefault(x =>
                x != null && string.Equals(NormalizePath(x.path), NormalizePath(path), StringComparison.OrdinalIgnoreCase));
            if (source == null)
            {
                config.tableSources.Add(new ItemIconTableSource
                {
                    path = path,
                    iconPathColumn = iconPathColumn
                });
                return;
            }

            source.iconPathColumn = iconPathColumn;
        }

        private static void SyncLegacyTablePaths(ItemIconValidatorConfig config)
        {
            List<string> paths = config.tableSources
                .Where(x => x != null && !string.IsNullOrWhiteSpace(x.path))
                .Select(x => x.path.Trim())
                .ToList();
            if (paths.Count == 0)
                paths.Add(DefaultItemTablePath);

            config.tablePaths = paths;
            config.tablePath = paths.FirstOrDefault() ?? DefaultItemTablePath;
        }

        private static bool IsDefaultItemTablePathOnly(List<string> paths)
        {
            if (paths == null || paths.Count != 1) return false;
            string path = NormalizePath(paths[0]).TrimEnd('/');
            return string.Equals(path, "Assets/Document/Item", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(path, DefaultItemTablePath, StringComparison.OrdinalIgnoreCase);
        }

        public static ItemIconValidationResult Scan(ItemIconValidatorConfig config, ItemIconValidatorPathContext pathContext = null)
        {
            activePathContext = pathContext;
            try
            {
                return ScanInternal(config);
            }
            finally
            {
                activePathContext = null;
            }
        }

        private static ItemIconValidationResult ScanInternal(ItemIconValidatorConfig config)
        {
            EnsureDefaults(config);
            var result = new ItemIconValidationResult
            {
                ScanTime = DateTime.Now,
                TablePath = config != null ? BuildTableSourceSignature(config) : "",
                TableSourceTicks = config != null ? GetTableSourceTicks(config) : 0L
            };

            if (config == null)
            {
                AddIssue(result, ItemIconIssueType.MissingTable, ItemIconIssueSeverity.Error, "Item 图标检测配置为空。", "", "", "", null);
                return result;
            }

            ReadTable(config, result);
            ScanRules(config, result);

            if (result.TableEntries.Count > 0 && !result.Issues.Any(x =>
                    x.Type == ItemIconIssueType.NoComparisonRule ||
                    x.Type == ItemIconIssueType.MissingBaseFolder ||
                    x.Type == ItemIconIssueType.MissingLowFolder))
            {
                CompareTableWithAssets(config, result);
                CompareFolderPairs(config, result);
            }

            return result;
        }

        public static string ExportFullReport(ItemIconValidationResult result, string directory)
        {
            if (result == null) return "";

            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, $"ItemIconCheck_Report_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
            var rows = new List<List<string>>
            {
                new List<string>
                {
                    "严重级别", "问题类型", "规则", "资源Key", "表格文件", "表格行", "图片路径列", "道具ID", "道具名称", "图标路径", "资源路径", "说明"
                }
            };

            foreach (ItemIconIssue issue in result.Issues)
            {
                ItemIconTableEntry entry = issue.TableEntry;
                rows.Add(new List<string>
                {
                    issue.Severity.ToString(),
                    issue.Type.ToString(),
                    issue.RuleName ?? "",
                    issue.Key ?? "",
                    entry != null ? entry.TablePath : "",
                    entry != null ? entry.RowNumber.ToString() : "",
                    entry != null ? entry.IconPathColumn : "",
                    entry != null ? entry.ItemId : "",
                    entry != null ? entry.ItemName : "",
                    entry != null ? entry.IconPath : "",
                    issue.AssetPath ?? "",
                    issue.Message ?? ""
                });
            }

            WriteCsv(path, rows);
            return path;
        }

        public static string ExportTableOnlyRows(ItemIconValidationResult result, string directory)
        {
            if (result == null) return "";

            var tableOnlyEntries = result.Issues
                .Where(x => x.Type == ItemIconIssueType.TableOnly && x.TableEntry != null)
                .Select(x => x.TableEntry)
                .GroupBy(x => $"{x.TablePath}|{x.RowNumber}|{x.IconPathColumn}|{x.IconPath}")
                .Select(x => x.First())
                .OrderBy(x => x.TablePath)
                .ThenBy(x => x.RowNumber)
                .ToList();

            if (tableOnlyEntries.Count == 0) return "";

            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, $"ItemIconCheck_TableOnly_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
            var rows = new List<List<string>>();

            var header = new List<string> { "检测时间", "表格文件", "表格行", "图片路径列", "资源Key", "图标路径", "道具ID", "道具名称" };
            if (result.TableHeaders.Count > 0)
            {
                header.AddRange(result.TableHeaders.Select(x => "原表_" + x));
            }
            rows.Add(header);

            foreach (ItemIconTableEntry entry in tableOnlyEntries)
            {
                var row = new List<string>
                {
                    result.ScanTime.ToString("yyyy-MM-dd HH:mm:ss"),
                    entry.TablePath,
                    entry.RowNumber.ToString(),
                    entry.IconPathColumn,
                    entry.Key,
                    entry.IconPath,
                    entry.ItemId,
                    entry.ItemName
                };
                row.AddRange(entry.OriginalRow);
                rows.Add(row);
            }

            WriteCsv(path, rows);
            result.ExportedTableOnlyPath = path;
            return path;
        }

        public static bool IsResultStale(ItemIconValidatorConfig config, out string reason)
        {
            reason = "";
            EnsureDefaults(config);
            if (config == null) return false;

            if (string.IsNullOrEmpty(config.lastScanTime))
            {
                reason = "尚未检测过，请先执行一次检测。";
                return true;
            }

            long tableTicks = GetTableSourceTicks(config);
            string tableSignature = BuildTableSourceSignature(config);
            if (!string.Equals(tableSignature, config.lastScanTablePath, StringComparison.OrdinalIgnoreCase))
            {
                reason = "表格文件/目录路径已变更，请重新检测。";
                return true;
            }

            if (tableTicks != config.lastScanTableWriteTicks)
            {
                reason = "表格文件或目录内容已变化，当前检测结果不是最新。";
                return true;
            }

            string signature = BuildRuleSignature(config);
            if (!string.Equals(signature, config.lastScanRuleSignature, StringComparison.Ordinal))
            {
                reason = "检测规则或列配置已变更，请重新检测。";
                return true;
            }

            return false;
        }

        public static void MarkScanFinished(ItemIconValidatorConfig config, ItemIconValidationResult result)
        {
            if (config == null || result == null) return;

            config.lastScanTime = result.ScanTime.ToString("yyyy-MM-dd HH:mm:ss");
            config.lastScanTablePath = string.IsNullOrEmpty(result.TablePath) ? BuildTableSourceSignature(config) : result.TablePath;
            config.lastScanTableWriteTicks = result.TableSourceTicks != 0L ? result.TableSourceTicks : GetTableSourceTicks(config);
            config.lastScanRuleSignature = BuildRuleSignature(config);
            config.lastScanHadErrors = result.HasErrors;
        }

        public static string BuildRuleSignature(ItemIconValidatorConfig config)
        {
            EnsureDefaults(config);
            if (config == null) return "";

            var sb = new StringBuilder();
            sb.Append(config.iconPathColumn).Append('|')
                .Append(config.itemIdColumn).Append('|')
                .Append(config.itemNameColumn).Append('|')
                .Append(config.firstRowIsHeader).Append('|')
                .Append(config.includeTableSubfolders).Append('|')
                .Append(config.compareByFileName).Append('|')
                .Append(config.imageExtensions).Append('|')
                .Append(config.warnAssetOnlyRows).Append('|');

            foreach (ItemIconComparisonRule rule in config.comparisonRules ?? new List<ItemIconComparisonRule>())
            {
                if (rule == null) continue;
                sb.Append(rule.enabled).Append(':')
                    .Append(NormalizePath(rule.name)).Append(':')
                    .Append(NormalizePath(rule.baseFolder)).Append(':')
                    .Append(NormalizePath(rule.lowFolder)).Append(':')
                    .Append(NormalizePath(rule.lowFileSuffix)).Append(':')
                    .Append(rule.includeSubfolders).Append(';');
            }

            return sb.ToString();
        }

        private static void ReadTable(ItemIconValidatorConfig config, ItemIconValidationResult result)
        {
            List<ItemIconTableSource> tableSources = GetTableSourceConfigs(config);
            var resolvedSources = new List<ItemIconResolvedTableSource>();
            var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (ItemIconTableSource source in tableSources)
            {
                if (source == null || string.IsNullOrWhiteSpace(source.path)) continue;

                List<string> sourceFiles = ResolveTableFiles(config, source.path);
                if (sourceFiles.Count == 0)
                {
                    AddIssue(result, ItemIconIssueType.MissingTable, ItemIconIssueSeverity.Error,
                        $"找不到 Item 表格：{source.path}", "", "", source.path, null);
                    continue;
                }

                foreach (string file in sourceFiles)
                {
                    string fullPath = Path.GetFullPath(file);
                    string sourceKey = fullPath + "|" + GetSourceIconColumn(source, config);
                    if (seenFiles.Add(sourceKey))
                    {
                        resolvedSources.Add(new ItemIconResolvedTableSource
                        {
                            Source = source,
                            FullPath = fullPath
                        });
                    }
                }
            }

            if (resolvedSources.Count == 0)
            {
                AddIssue(result, ItemIconIssueType.MissingTable, ItemIconIssueSeverity.Error,
                    "找不到任何可读取的 Item 表格。请新增表格文件、表格目录，或类似 Assets/Document/Item 的无扩展名路径。", "", "", BuildTableSourceSignature(config), null);
                return;
            }

            result.TableFiles = resolvedSources
                .Select(x => ToTablePath(x.FullPath))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var seenKeys = new Dictionary<string, ItemIconTableEntry>();

            foreach (ItemIconResolvedTableSource resolvedSource in resolvedSources)
            {
                string tablePath = resolvedSource.FullPath;
                string iconPathColumnName = GetSourceIconColumn(resolvedSource.Source, config);
                try
                {
                    RedGoldTableData table;
                    string ext = Path.GetExtension(tablePath).ToLowerInvariant();
                    if (ext == ".xlsx")
                        table = ExcelFileParser.ReadTable(tablePath);
                    else
                        table = DelimitedFileParser.ReadTable(tablePath);

                    if (table == null || table.Rows == null || table.Rows.Count == 0)
                    {
                        AddIssue(result, ItemIconIssueType.MissingTable, ItemIconIssueSeverity.Error,
                            $"表格没有可读取的数据：{ToTablePath(tablePath)}", "", "", tablePath, null);
                        continue;
                    }

                    List<string> headers = config.firstRowIsHeader ? table.Rows[0] : new List<string>();
                    if (headers != null && result.TableHeaders.Count == 0)
                        result.TableHeaders = new List<string>(headers);

                    int iconColumn = ResolveColumnIndex(iconPathColumnName, headers, config.firstRowIsHeader,
                        "ICON路径", "图标路径", "Icon路径", "ICON", "Icon", "icon", "IconPath", "iconPath", "sMiniIcons", "MiniIcons", "miniIcons");
                    if (iconColumn < 0)
                    {
                        AddIssue(result, ItemIconIssueType.MissingIconColumn, ItemIconIssueSeverity.Error,
                            $"找不到图标路径列：{iconPathColumnName}（表格：{ToTablePath(tablePath)}）", "", "", tablePath, null);
                        continue;
                    }

                    int idColumn = ResolveColumnIndex(config.itemIdColumn, headers, config.firstRowIsHeader,
                        "道具ID", "ID", "id", "ItemId", "ItemID");
                    int nameColumn = ResolveColumnIndex(config.itemNameColumn, headers, config.firstRowIsHeader,
                        "道具名称", "名称", "Name", "name", "ItemName");
                    int startRow = config.firstRowIsHeader ? 1 : 0;
                    string tableAssetPath = ToTablePath(tablePath);
                    string tableName = Path.GetFileName(tablePath);

                    for (int i = startRow; i < table.Rows.Count; i++)
                    {
                        List<string> row = table.Rows[i];
                        string rawIconPath = RedGoldTableData.GetCell(row, iconColumn).Trim();
                        foreach (string iconPath in ExtractIconPaths(rawIconPath))
                        {
                            if (string.IsNullOrEmpty(iconPath)) continue;

                            var entry = new ItemIconTableEntry
                            {
                                TablePath = tableAssetPath,
                                TableName = tableName,
                                RowNumber = i + 1,
                                IconPathColumn = iconPathColumnName,
                                IconPath = iconPath,
                                ItemId = idColumn >= 0 ? RedGoldTableData.GetCell(row, idColumn) : "",
                                ItemName = nameColumn >= 0 ? RedGoldTableData.GetCell(row, nameColumn) : "",
                                Key = MakeKey(iconPath, config.compareByFileName),
                                OriginalRow = new List<string>(row)
                            };

                            result.TableEntries.Add(entry);

                            if (!string.IsNullOrEmpty(entry.Key))
                            {
                                if (seenKeys.TryGetValue(entry.Key, out ItemIconTableEntry oldEntry))
                                {
                                    AddIssue(result, ItemIconIssueType.DuplicateTableKey, ItemIconIssueSeverity.Warning,
                                        $"表格中存在重复图标 Key，首次出现于 {oldEntry.TableName} 第 {oldEntry.RowNumber} 行，当前位于 {entry.TableName} 第 {entry.RowNumber} 行。",
                                        "", entry.Key, entry.IconPath, entry);
                                }
                                else
                                {
                                    seenKeys.Add(entry.Key, entry);
                                }
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    result.ErrorMessage = ex.Message;
                    AddIssue(result, ItemIconIssueType.MissingTable, ItemIconIssueSeverity.Error,
                        $"读取表格失败：{ToTablePath(tablePath)}\n{ex.Message}", "", "", tablePath, null);
                }
            }
        }

        private static List<string> ResolveTableFiles(ItemIconValidatorConfig config, string tableSource)
        {
            var result = new List<string>();
            if (config == null || string.IsNullOrEmpty(tableSource)) return result;

            string sourcePath = ToAbsolutePath(tableSource);
            if (string.IsNullOrEmpty(sourcePath)) return result;

            if (File.Exists(sourcePath))
            {
                if (IsSupportedTableFile(sourcePath))
                    result.Add(sourcePath);
                return result;
            }

            string implicitFile = ResolveImplicitTableFile(sourcePath);
            if (!string.IsNullOrEmpty(implicitFile))
            {
                result.Add(implicitFile);
                return result;
            }

            if (!Directory.Exists(sourcePath))
                return result;

            SearchOption option = config.includeTableSubfolders ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
            return Directory.GetFiles(sourcePath, "*.*", option)
                .Where(IsSupportedTableFile)
                .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static List<ItemIconTableSource> GetTableSourceConfigs(ItemIconValidatorConfig config)
        {
            EnsureDefaults(config);
            if (config == null) return new List<ItemIconTableSource>();

            return (config.tableSources ?? new List<ItemIconTableSource>())
                .Where(x => x != null && !string.IsNullOrWhiteSpace(x.path))
                .GroupBy(x => NormalizePath(x.path) + "|" + NormalizePath(GetSourceIconColumn(x, config)), StringComparer.OrdinalIgnoreCase)
                .Select(x => x.First())
                .ToList();
        }

        private static string BuildTableSourceSignature(ItemIconValidatorConfig config)
        {
            return string.Join(";", GetTableSourceConfigs(config)
                .Select(x => NormalizePath(x.path) + "|" + NormalizePath(GetSourceIconColumn(x, config))));
        }

        private static string GetSourceIconColumn(ItemIconTableSource source, ItemIconValidatorConfig config)
        {
            string column = source != null ? source.iconPathColumn : "";
            if (string.IsNullOrWhiteSpace(column))
                column = config != null ? config.iconPathColumn : "";
            return string.IsNullOrWhiteSpace(column) ? DefaultItemIconColumn : column.Trim();
        }

        private static string ResolveImplicitTableFile(string pathWithoutExtension)
        {
            foreach (string ext in SupportedTableExtensions)
            {
                string candidate = pathWithoutExtension + ext;
                if (File.Exists(candidate) && IsSupportedTableFile(candidate))
                    return candidate;
            }

            return "";
        }

        private static bool IsSupportedTableFile(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            string fileName = Path.GetFileName(path);
            if (string.IsNullOrEmpty(fileName) || fileName.StartsWith("~$", StringComparison.OrdinalIgnoreCase))
                return false;

            string ext = Path.GetExtension(path).ToLowerInvariant();
            return SupportedTableExtensions.Contains(ext);
        }

        private static void ScanRules(ItemIconValidatorConfig config, ItemIconValidationResult result)
        {
            HashSet<string> extensions = ParseExtensions(config.imageExtensions);

            foreach (ItemIconComparisonRule rule in config.comparisonRules ?? new List<ItemIconComparisonRule>())
            {
                if (rule == null || !rule.enabled) continue;

                var scan = new ItemIconRuleScan { Rule = rule };
                result.RuleScans.Add(scan);

                ScanFolder(rule, true, extensions, config.compareByFileName, scan, result);
                ScanFolder(rule, false, extensions, config.compareByFileName, scan, result);
            }

            if (result.RuleScans.Count == 0)
            {
                AddIssue(result, ItemIconIssueType.NoComparisonRule, ItemIconIssueSeverity.Error,
                    "没有启用的对比路径规则，请至少新增或启用一条 Atlas 对比规则。", "", "", "", null);
            }
        }

        private static void ScanFolder(
            ItemIconComparisonRule rule,
            bool isBaseFolder,
            HashSet<string> extensions,
            bool compareByFileName,
            ItemIconRuleScan scan,
            ItemIconValidationResult result)
        {
            string folder = isBaseFolder ? rule.baseFolder : rule.lowFolder;
            string absFolder = ToAbsolutePath(folder);
            if (string.IsNullOrEmpty(absFolder) || !Directory.Exists(absFolder))
            {
                AddIssue(result,
                    isBaseFolder ? ItemIconIssueType.MissingBaseFolder : ItemIconIssueType.MissingLowFolder,
                    ItemIconIssueSeverity.Error,
                    $"{(isBaseFolder ? "原图" : "Low 图")}文件夹不存在：{folder}",
                    rule.name,
                    "",
                    folder,
                    null);
                return;
            }

            SearchOption option = rule.includeSubfolders ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
            foreach (string file in Directory.GetFiles(absFolder, "*.*", option))
            {
                string ext = Path.GetExtension(file).TrimStart('.').ToLowerInvariant();
                if (!extensions.Contains(ext)) continue;

                string assetPath = ToTablePath(file);
                string key = MakeKey(assetPath, compareByFileName);
                if (!isBaseFolder)
                    key = StripLowSuffixFromKey(key, rule.lowFileSuffix);
                if (string.IsNullOrEmpty(key)) continue;

                var entry = new ItemIconFileEntry
                {
                    Key = key,
                    AssetPath = assetPath,
                    AbsolutePath = file,
                    FileName = Path.GetFileName(file),
                    RuleName = rule.name
                };

                Dictionary<string, List<ItemIconFileEntry>> target = isBaseFolder ? scan.BaseImages : scan.LowImages;
                if (!target.TryGetValue(key, out List<ItemIconFileEntry> list))
                {
                    list = new List<ItemIconFileEntry>();
                    target.Add(key, list);
                }
                list.Add(entry);
            }
        }

        private static void CompareTableWithAssets(ItemIconValidatorConfig config, ItemIconValidationResult result)
        {
            foreach (ItemIconTableEntry entry in result.TableEntries)
            {
                List<ItemIconRuleScan> candidateRules = GetCandidateRules(entry.IconPath, result.RuleScans);
                if (candidateRules.Count == 0)
                    candidateRules = result.RuleScans;

                bool hasBase = candidateRules.Any(x => x.BaseImages.ContainsKey(entry.Key));
                bool hasLow = candidateRules.Any(x => x.LowImages.ContainsKey(entry.Key));
                string ruleName = candidateRules.Count == 1 && candidateRules[0].Rule != null ? candidateRules[0].Rule.name : "";

                if (!hasBase && !hasLow)
                {
                    AddIssue(result, ItemIconIssueType.TableOnly, ItemIconIssueSeverity.Error,
                        $"表格新增但原图和 Low 图都不存在：{entry.IconPath}",
                        ruleName, entry.Key, entry.IconPath, entry);
                }
                else if (!hasBase)
                {
                    AddIssue(result, ItemIconIssueType.MissingBaseImage, ItemIconIssueSeverity.Error,
                        $"表格有记录且 Low 图存在，但原图缺失：{entry.IconPath}",
                        ruleName, entry.Key, entry.IconPath, entry);
                }
                else if (!hasLow)
                {
                    AddIssue(result, ItemIconIssueType.MissingLowImage, ItemIconIssueSeverity.Error,
                        $"表格有记录且原图存在，但 Low 图缺失：{entry.IconPath}",
                        ruleName, entry.Key, entry.IconPath, entry);
                }
            }
        }

        private static void CompareFolderPairs(ItemIconValidatorConfig config, ItemIconValidationResult result)
        {
            HashSet<string> tableKeys = new HashSet<string>(result.TableEntries.Select(x => x.Key).Where(x => !string.IsNullOrEmpty(x)));

            foreach (ItemIconRuleScan scan in result.RuleScans)
            {
                string ruleName = scan.Rule != null ? scan.Rule.name : "";

                foreach (string key in scan.BaseImages.Keys.OrderBy(x => x))
                {
                    if (!scan.LowImages.ContainsKey(key))
                    {
                        if (tableKeys.Contains(key)) continue;
                        ItemIconFileEntry file = scan.BaseImages[key].FirstOrDefault();
                        AddIssue(result, ItemIconIssueType.MissingLowImage, ItemIconIssueSeverity.Error,
                            $"原图存在但 Low 图缺失：{file?.AssetPath}",
                            ruleName, key, file?.AssetPath, null);
                    }
                }

                foreach (string key in scan.LowImages.Keys.OrderBy(x => x))
                {
                    if (!scan.BaseImages.ContainsKey(key))
                    {
                        if (tableKeys.Contains(key)) continue;
                        ItemIconFileEntry file = scan.LowImages[key].FirstOrDefault();
                        AddIssue(result, ItemIconIssueType.MissingBaseImage, ItemIconIssueSeverity.Error,
                            $"Low 图存在但原图缺失：{file?.AssetPath}",
                            ruleName, key, file?.AssetPath, null);
                    }
                }

                if (!config.warnAssetOnlyRows) continue;

                IEnumerable<string> unionKeys = scan.BaseImages.Keys.Union(scan.LowImages.Keys).OrderBy(x => x);
                foreach (string key in unionKeys)
                {
                    if (tableKeys.Contains(key)) continue;
                    if (!scan.BaseImages.ContainsKey(key) || !scan.LowImages.ContainsKey(key)) continue;

                    ItemIconFileEntry file = scan.BaseImages.ContainsKey(key)
                        ? scan.BaseImages[key].FirstOrDefault()
                        : scan.LowImages[key].FirstOrDefault();
                    AddIssue(result, ItemIconIssueType.AssetOnly, ItemIconIssueSeverity.Warning,
                        $"图标资源存在但表格中没有对应记录，可能是表格删除后资源未清理：{file?.AssetPath}",
                        ruleName, key, file?.AssetPath, null);
                }
            }
        }

        private static List<ItemIconRuleScan> GetCandidateRules(string iconPath, List<ItemIconRuleScan> scans)
        {
            string normalizedIconPath = NormalizePath(iconPath);
            if (string.IsNullOrEmpty(normalizedIconPath) || !normalizedIconPath.Contains("/"))
                return new List<ItemIconRuleScan>();

            var result = new List<ItemIconRuleScan>();
            foreach (ItemIconRuleScan scan in scans)
            {
                if (scan.Rule == null) continue;
                string baseFolder = NormalizeFolder(scan.Rule.baseFolder);
                string lowFolder = NormalizeFolder(scan.Rule.lowFolder);
                if ((!string.IsNullOrEmpty(baseFolder) && normalizedIconPath.StartsWith(baseFolder, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrEmpty(lowFolder) && normalizedIconPath.StartsWith(lowFolder, StringComparison.OrdinalIgnoreCase)))
                {
                    result.Add(scan);
                }
            }
            return result;
        }

        private static int ResolveColumnIndex(string columnName, List<string> headers, bool firstRowIsHeader, params string[] fallbackColumnNames)
        {
            if (string.IsNullOrEmpty(columnName))
                columnName = "";

            string trimmed = columnName.Trim();
            if (int.TryParse(trimmed, out int numericColumn))
            {
                return numericColumn > 0 ? numericColumn - 1 : numericColumn;
            }

            if (firstRowIsHeader && headers != null)
            {
                int exactIndex = FindHeaderIndex(headers, trimmed);
                if (exactIndex >= 0) return exactIndex;

                foreach (string fallback in fallbackColumnNames ?? new string[0])
                {
                    int fallbackIndex = FindHeaderIndex(headers, fallback);
                    if (fallbackIndex >= 0) return fallbackIndex;
                }
            }

            return -1;
        }

        private static int FindHeaderIndex(List<string> headers, string columnName)
        {
            if (string.IsNullOrEmpty(columnName)) return -1;
            for (int i = 0; i < headers.Count; i++)
            {
                if (string.Equals((headers[i] ?? "").Trim(), columnName.Trim(), StringComparison.OrdinalIgnoreCase))
                    return i;
            }
            return -1;
        }

        private static HashSet<string> ParseExtensions(string extensionCsv)
        {
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in (extensionCsv ?? "").Split(new[] { ',', ';', '|' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string ext = raw.Trim().TrimStart('.').ToLowerInvariant();
                if (!string.IsNullOrEmpty(ext)) result.Add(ext);
            }
            if (result.Count == 0) result.Add("png");
            return result;
        }

        private static IEnumerable<string> ExtractIconPaths(string rawValue)
        {
            if (string.IsNullOrWhiteSpace(rawValue))
                yield break;

            string[] parts = rawValue.Split(new[] { '\r', '\n', ';', '|', ',' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string part in parts)
            {
                string path = part.Trim().Trim('"', '\'', '[', ']', '{', '}');
                if (!string.IsNullOrWhiteSpace(path))
                    yield return path;
            }
        }

        private static string MakeKey(string value, bool compareByFileName)
        {
            string normalized = NormalizePath(value);
            if (string.IsNullOrEmpty(normalized)) return "";

            if (compareByFileName)
            {
                string fileName = Path.GetFileName(normalized);
                string withoutExt = Path.GetFileNameWithoutExtension(fileName);
                return (string.IsNullOrEmpty(withoutExt) ? fileName : withoutExt).Trim().ToLowerInvariant();
            }

            string noExtension = Path.Combine(
                Path.GetDirectoryName(normalized) ?? "",
                Path.GetFileNameWithoutExtension(normalized) ?? "").Replace('\\', '/');
            return noExtension.Trim('/').ToLowerInvariant();
        }

        private static string StripLowSuffixFromKey(string key, string suffix)
        {
            if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(suffix))
                return key;

            string normalizedSuffix = suffix.Trim().Trim('"').ToLowerInvariant();
            if (string.IsNullOrEmpty(normalizedSuffix))
                return key;

            return key.EndsWith(normalizedSuffix, StringComparison.OrdinalIgnoreCase)
                ? key.Substring(0, key.Length - normalizedSuffix.Length)
                : key;
        }

        private static string ToAbsolutePath(string path)
        {
            if (activePathContext == null)
                return RedGoldPathHelper.ToAbsolutePath(path);

            if (string.IsNullOrEmpty(path)) return "";
            string normalized = path.Replace('\\', '/').Trim();
            if (string.IsNullOrEmpty(normalized)) return "";

            if (Path.IsPathRooted(normalized))
                return normalized;

            if (normalized.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) || normalized == "Assets")
            {
                return Path.Combine(activePathContext.ProjectRoot, normalized).Replace('\\', '/');
            }

            return Path.GetFullPath(normalized).Replace('\\', '/');
        }

        private static string ToTablePath(string absolutePath)
        {
            if (activePathContext == null)
                return RedGoldPathHelper.ToTablePath(absolutePath);

            if (string.IsNullOrEmpty(absolutePath)) return "";
            string full = Path.GetFullPath(absolutePath).Replace('\\', '/');
            string dataPath = activePathContext.DataPath;
            if (!string.IsNullOrEmpty(dataPath) && full.StartsWith(dataPath, StringComparison.OrdinalIgnoreCase))
                return "Assets" + full.Substring(dataPath.Length);

            return full;
        }

        private static long GetTableSourceTicks(ItemIconValidatorConfig config)
        {
            if (config == null) return 0L;

            List<ItemIconResolvedTableSource> sources = GetTableSourceConfigs(config)
                .SelectMany(source => ResolveTableFiles(config, source.path)
                    .Select(file => new ItemIconResolvedTableSource
                    {
                        Source = source,
                        FullPath = file
                    }))
                .GroupBy(x => Path.GetFullPath(x.FullPath) + "|" + GetSourceIconColumn(x.Source, config), StringComparer.OrdinalIgnoreCase)
                .Select(x => x.First())
                .ToList();
            if (sources.Count == 0) return 0L;

            unchecked
            {
                long hash = 17L;
                foreach (ItemIconResolvedTableSource source in sources.OrderBy(x => x.FullPath, StringComparer.OrdinalIgnoreCase))
                {
                    string file = source.FullPath;
                    FileInfo info = new FileInfo(file);
                    hash = hash * 31 + StringComparer.OrdinalIgnoreCase.GetHashCode(ToTablePath(file));
                    hash = hash * 31 + StringComparer.OrdinalIgnoreCase.GetHashCode(GetSourceIconColumn(source.Source, config));
                    hash = hash * 31 + info.LastWriteTimeUtc.Ticks;
                    hash = hash * 31 + info.Length;
                }
                return hash;
            }
        }

        private static string NormalizeFolder(string path)
        {
            string normalized = NormalizePath(path).TrimEnd('/');
            return string.IsNullOrEmpty(normalized) ? "" : normalized + "/";
        }

        private static string NormalizePath(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            return path.Trim().Trim('"').Replace('\\', '/');
        }

        private static void AddIssue(
            ItemIconValidationResult result,
            ItemIconIssueType type,
            ItemIconIssueSeverity severity,
            string message,
            string ruleName,
            string key,
            string assetPath,
            ItemIconTableEntry entry)
        {
            result.Issues.Add(new ItemIconIssue
            {
                Type = type,
                Severity = severity,
                Message = message,
                RuleName = ruleName,
                Key = key,
                AssetPath = assetPath,
                TableEntry = entry
            });
        }

        private static void WriteCsv(string path, List<List<string>> rows)
        {
            var sb = new StringBuilder();
            sb.Append('\uFEFF');
            foreach (List<string> row in rows)
            {
                for (int i = 0; i < row.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append(EscapeCsv(row[i]));
                }
                sb.AppendLine();
            }
            File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
        }

        private static string EscapeCsv(string value)
        {
            value = value ?? "";
            if (value.IndexOfAny(new[] { ',', '"', '\r', '\n' }) < 0)
                return value;
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }
    }
}
