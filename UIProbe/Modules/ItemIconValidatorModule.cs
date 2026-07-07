using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace UIProbe
{
    internal sealed class ItemIconValidatorModule : UIProbeModuleBase
    {
        public override string Id => "itemIconValidator";
        public override string DisplayName => "Item图标检测";
        public override Tab Tab => Tab.ItemIconValidator;
        public override bool IsVisible(UIProbeConfig config) => config == null || config.modulesVisibility.showItemIconValidator;

        private readonly ConfigService _configService;
        private ItemIconValidationResult lastResult;
        private Vector2 resultScrollPos;
        private bool foldTable = true;
        private bool foldRules = true;
        private bool foldOptions = true;
        private bool foldResults = true;
        private bool showOnlyComparisonRuleResults = false;
        private bool hideErrorResults = false;
        private bool hideWarningResults = false;
        private bool isScanning;
        private string scanStatus = "";
        private double lastFreshnessCheckTime = -999d;
        private double lastScanRepaintTime;
        private bool cachedIsStale;
        private string cachedFreshnessReason = "";
        private const int MaxVisibleIssueCount = 300;

        private UIProbeConfig config => _configService?.Config;
        private ItemIconValidatorConfig validatorConfig
        {
            get
            {
                if (config == null) return null;
                if (config.itemIconValidator == null)
                    config.itemIconValidator = new ItemIconValidatorConfig();
                ItemIconValidator.EnsureDefaults(config.itemIconValidator);
                return config.itemIconValidator;
            }
        }

        public ItemIconValidatorModule(ConfigService configService)
        {
            _configService = configService;
        }

        public override void Apply()
        {
            ItemIconValidator.EnsureDefaults(validatorConfig);
        }

        public override void Collect()
        {
            ItemIconValidator.EnsureDefaults(validatorConfig);
        }

        public override void OnWindowUpdate()
        {
            if (isScanning)
            {
                double now = EditorApplication.timeSinceStartup;
                if (now - lastScanRepaintTime >= 0.1d)
                {
                    lastScanRepaintTime = now;
                    Window?.Repaint();
                }
            }
        }

        public override void Draw()
        {
            ItemIconValidatorConfig cfg = validatorConfig;
            if (cfg == null)
            {
                EditorGUILayout.HelpBox("配置未加载，无法使用 Item 图标检测。", MessageType.Error);
                return;
            }

            EditorGUILayout.LabelField("Item 表格与图标完整性检测", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(
                "用于核对 Assets/Document 下指定表格图片路径列、原图 Atlas 文件夹、对应 _Low 文件夹是否对齐。每张表可以单独设置图片路径列。",
                MessageType.Info);

            if (isScanning)
            {
                float pulse = Mathf.PingPong((float)EditorApplication.timeSinceStartup * 0.45f, 1f);
                EditorGUI.ProgressBar(EditorGUILayout.GetControlRect(GUILayout.Height(18)), pulse, string.IsNullOrEmpty(scanStatus) ? "扫描中..." : scanStatus);
                EditorGUILayout.Space(3);
            }

            DrawFreshnessWarning(cfg);
            DrawTableSettings(cfg);
            EditorGUILayout.Space(4);
            DrawRuleSettings(cfg);
            EditorGUILayout.Space(4);
            DrawOptions(cfg);
            EditorGUILayout.Space(8);
            DrawActions(cfg);
            EditorGUILayout.Space(8);
            DrawResults(cfg);
        }

        private void DrawFreshnessWarning(ItemIconValidatorConfig cfg)
        {
            if (isScanning)
            {
                EditorGUILayout.HelpBox("正在后台扫描，扫描期间暂不刷新最新性判断。", MessageType.Info);
                return;
            }

            double now = EditorApplication.timeSinceStartup;
            if (now - lastFreshnessCheckTime > 2d)
            {
                cachedIsStale = ItemIconValidator.IsResultStale(cfg, out cachedFreshnessReason);
                lastFreshnessCheckTime = now;
            }

            if (cachedIsStale)
            {
                EditorGUILayout.HelpBox(cachedFreshnessReason, MessageType.Warning);
            }
            else if (!string.IsNullOrEmpty(cfg.lastScanTime))
            {
                MessageType type = cfg.lastScanHadErrors ? MessageType.Warning : MessageType.Info;
                EditorGUILayout.HelpBox($"上次检测时间：{cfg.lastScanTime}，当前表格和规则未变化。", type);
            }
        }

        private void DrawTableSettings(ItemIconValidatorConfig cfg)
        {
            foldTable = EditorGUILayout.Foldout(foldTable, "表格设置", true, EditorStyles.foldoutHeader);
            if (!foldTable) return;

            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUI.BeginChangeCheck();

            if (cfg.tableSources == null)
                cfg.tableSources = new List<ItemIconTableSource>();
            if (cfg.tableSources.Count == 0)
                ItemIconValidator.AddDefaultTableSources(cfg);

            EditorGUILayout.LabelField("表格文件/目录与图片路径列:", EditorStyles.miniLabel);
            int removeIndex = -1;
            for (int i = 0; i < cfg.tableSources.Count; i++)
            {
                int capturedIndex = i;
                if (cfg.tableSources[i] == null)
                    cfg.tableSources[i] = new ItemIconTableSource();

                ItemIconTableSource source = cfg.tableSources[i];
                EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.LabelField($"#{i + 1}", GUILayout.Width(24));
                source.path = EditorGUILayout.TextField(source.path);
                if (GUILayout.Button("文件", GUILayout.Width(42)))
                {
                    string p = EditorUtility.OpenFilePanel("选择 Item 表格", RedGoldPathHelper.GetExistingDirectory(source.path), "csv,tsv,xlsx");
                    if (!string.IsNullOrEmpty(p))
                        cfg.tableSources[capturedIndex].path = RedGoldPathHelper.ToTablePath(p);
                }
                if (GUILayout.Button("目录", GUILayout.Width(42)))
                {
                    string p = EditorUtility.OpenFolderPanel("选择 Item 表格目录", RedGoldPathHelper.GetExistingDirectory(source.path), "");
                    if (!string.IsNullOrEmpty(p))
                        cfg.tableSources[capturedIndex].path = RedGoldPathHelper.ToTablePath(p);
                }
                if (GUILayout.Button("删", GUILayout.Width(28)))
                {
                    removeIndex = capturedIndex;
                }
                EditorGUILayout.EndHorizontal();

                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.LabelField("图片列", GUILayout.Width(52));
                source.iconPathColumn = EditorGUILayout.TextField(source.iconPathColumn);
                EditorGUILayout.EndHorizontal();
                EditorGUILayout.EndVertical();
            }

            if (removeIndex >= 0)
            {
                cfg.tableSources.RemoveAt(removeIndex);
                if (cfg.tableSources.Count == 0)
                    ItemIconValidator.AddDefaultTableSources(cfg);
            }

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("+ 新增表格", EditorStyles.miniButton))
            {
                cfg.tableSources.Add(new ItemIconTableSource
                {
                    path = "",
                    iconPathColumn = cfg.iconPathColumn
                });
            }
            if (GUILayout.Button("补默认两张表", EditorStyles.miniButton))
            {
                ItemIconValidator.AddDefaultTableSources(cfg);
            }
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();

            cfg.includeTableSubfolders = EditorGUILayout.ToggleLeft("目录模式包含子目录表格", cfg.includeTableSubfolders);
            cfg.firstRowIsHeader = EditorGUILayout.ToggleLeft("首行为表头", cfg.firstRowIsHeader);
            cfg.iconPathColumn = EditorGUILayout.TextField("默认图片路径列", cfg.iconPathColumn);
            cfg.itemIdColumn = EditorGUILayout.TextField("道具ID列", cfg.itemIdColumn);
            cfg.itemNameColumn = EditorGUILayout.TextField("道具名称列", cfg.itemNameColumn);
            cfg.compareByFileName = EditorGUILayout.ToggleLeft("按文件名对齐（忽略路径和扩展名）", cfg.compareByFileName);
            cfg.imageExtensions = EditorGUILayout.TextField("图片扩展名", cfg.imageExtensions);

            if (EditorGUI.EndChangeCheck())
            {
                SyncLegacyTablePath(cfg);
                SaveConfig();
            }

            EditorGUILayout.EndVertical();
        }

        private void DrawRuleSettings(ItemIconValidatorConfig cfg)
        {
            foldRules = EditorGUILayout.Foldout(foldRules, "对比路径规则", true, EditorStyles.foldoutHeader);
            if (!foldRules) return;

            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.HelpBox("每条规则代表一组原图目录和 Low 图目录，例如 Atlas_Item 对 Atlas_Item_Low。可新增、删除或手动维护路径。", MessageType.None);

            int removeIndex = -1;
            for (int i = 0; i < cfg.comparisonRules.Count; i++)
            {
                ItemIconComparisonRule rule = cfg.comparisonRules[i];
                if (rule == null) continue;

                EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                EditorGUI.BeginChangeCheck();

                EditorGUILayout.BeginHorizontal();
                rule.enabled = EditorGUILayout.Toggle(rule.enabled, GUILayout.Width(18));
                rule.name = EditorGUILayout.TextField(rule.name);
                if (GUILayout.Button("删", GUILayout.Width(28)))
                {
                    removeIndex = i;
                }
                EditorGUILayout.EndHorizontal();

                DrawFolderField("原图目录", ref rule.baseFolder);
                DrawFolderField("Low目录", ref rule.lowFolder);
                rule.lowFileSuffix = EditorGUILayout.TextField("Low文件后缀", string.IsNullOrEmpty(rule.lowFileSuffix) ? "_Low" : rule.lowFileSuffix);

                EditorGUILayout.BeginHorizontal();
                rule.includeSubfolders = EditorGUILayout.ToggleLeft("包含子目录", rule.includeSubfolders, GUILayout.Width(100));
                if (GUILayout.Button("按原图目录生成 _Low 路径", EditorStyles.miniButton, GUILayout.Width(160)))
                {
                    rule.lowFolder = BuildLowFolder(rule.baseFolder);
                }
                GUILayout.FlexibleSpace();
                EditorGUILayout.EndHorizontal();

                if (EditorGUI.EndChangeCheck())
                    SaveConfig();

                EditorGUILayout.EndVertical();

                if (removeIndex >= 0)
                    break;
            }

            if (removeIndex >= 0)
            {
                cfg.comparisonRules.RemoveAt(removeIndex);
                SaveConfig();
            }

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("+ 新增规则"))
            {
                cfg.comparisonRules.Add(new ItemIconComparisonRule
                {
                    name = $"Atlas_Item_{cfg.comparisonRules.Count + 1}",
                    baseFolder = "Assets/UI/UITexture/Atlas/Atlas_Item",
                    lowFolder = "Assets/UI/UITexture/Atlas/Atlas_Item_Low",
                    lowFileSuffix = "_Low",
                    enabled = true
                });
                SaveConfig();
            }
            if (GUILayout.Button("补回默认规则"))
            {
                cfg.comparisonRules.Add(new ItemIconComparisonRule
                {
                    name = "Atlas_Item",
                    baseFolder = "Assets/UI/UITexture/Atlas/Atlas_Item",
                    lowFolder = "Assets/UI/UITexture/Atlas/Atlas_Item_Low",
                    lowFileSuffix = "_Low",
                    enabled = true
                });
                SaveConfig();
            }
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.EndVertical();
        }

        private void DrawOptions(ItemIconValidatorConfig cfg)
        {
            foldOptions = EditorGUILayout.Foldout(foldOptions, "检测与导出选项", true, EditorStyles.foldoutHeader);
            if (!foldOptions) return;

            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUI.BeginChangeCheck();
            cfg.warnAssetOnlyRows = EditorGUILayout.ToggleLeft("报告“图标存在但表格没有”的项", cfg.warnAssetOnlyRows);
            cfg.autoExportTableOnlyRows = EditorGUILayout.ToggleLeft("检测到表格新增但图标缺失时自动导出新增项表格", cfg.autoExportTableOnlyRows);
            cfg.showDialogOnTableOnlyRows = EditorGUILayout.ToggleLeft("检测到表格新增但图标缺失时弹窗提示", cfg.showDialogOnTableOnlyRows);
            if (EditorGUI.EndChangeCheck())
                SaveConfig();
            EditorGUILayout.EndVertical();
        }

        private void DrawActions(ItemIconValidatorConfig cfg)
        {
            EditorGUILayout.BeginHorizontal();
            EditorGUI.BeginDisabledGroup(isScanning);
            GUI.backgroundColor = new Color(0.45f, 0.85f, 0.55f);
            if (GUILayout.Button("开始检测", GUILayout.Height(30)))
            {
                RunScan(cfg);
            }
            GUI.backgroundColor = Color.white;
            EditorGUI.EndDisabledGroup();

            EditorGUI.BeginDisabledGroup(lastResult == null || isScanning);
            if (GUILayout.Button("清除扫描结果", GUILayout.Height(30)))
            {
                ClearScanResult();
            }
            EditorGUI.EndDisabledGroup();
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.BeginHorizontal();
            EditorGUI.BeginDisabledGroup(lastResult == null || lastResult.Issues.Count == 0 || isScanning);
            if (GUILayout.Button("导出完整报告", GUILayout.Height(30)))
            {
                string path = ItemIconValidator.ExportFullReport(lastResult, GetExportDirectory());
                if (!string.IsNullOrEmpty(path))
                {
                    EditorUtility.DisplayDialog("导出成功", $"完整报告已导出：\n{path}", "确定");
                    EditorUtility.RevealInFinder(path);
                }
            }
            EditorGUI.EndDisabledGroup();

            EditorGUI.BeginDisabledGroup(lastResult == null || lastResult.TableOnlyCount == 0 || isScanning);
            if (GUILayout.Button("导出表格新增项", GUILayout.Height(30)))
            {
                string path = ItemIconValidator.ExportTableOnlyRows(lastResult, GetExportDirectory());
                if (!string.IsNullOrEmpty(path))
                {
                    EditorUtility.DisplayDialog("导出成功", $"表格新增项已导出：\n{path}", "确定");
                    EditorUtility.RevealInFinder(path);
                }
            }
            EditorGUI.EndDisabledGroup();

            if (GUILayout.Button("打开导出目录", GUILayout.Height(30)))
            {
                EditorUtility.RevealInFinder(GetExportDirectory());
            }

            EditorGUILayout.EndHorizontal();
        }

        private void DrawResults(ItemIconValidatorConfig cfg)
        {
            if (lastResult == null) return;

            foldResults = EditorGUILayout.Foldout(foldResults, "检测结果", true, EditorStyles.foldoutHeader);
            if (!foldResults) return;

            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.LabelField(
                $"表格文件：{lastResult.TableFiles.Count}  表格记录：{lastResult.TableEntries.Count}  原图：{lastResult.BaseImageCount}  Low图：{lastResult.LowImageCount}  错误：{lastResult.ErrorCount}  警告：{lastResult.WarningCount}",
                EditorStyles.boldLabel);

            if (lastResult.TableFiles.Count > 0)
            {
                EditorGUILayout.LabelField("已读取表格:", EditorStyles.miniLabel);
                foreach (string tableFile in lastResult.TableFiles.Take(5))
                {
                    EditorGUILayout.LabelField(tableFile, EditorStyles.wordWrappedMiniLabel);
                }
                if (lastResult.TableFiles.Count > 5)
                {
                    EditorGUILayout.LabelField($"... 以及其它 {lastResult.TableFiles.Count - 5} 个表格", EditorStyles.miniLabel);
                }
            }

            if (!string.IsNullOrEmpty(lastResult.ExportedTableOnlyPath))
            {
                EditorGUILayout.LabelField($"新增项表格：{lastResult.ExportedTableOnlyPath}", EditorStyles.wordWrappedMiniLabel);
            }

            if (lastResult.Issues.Count == 0)
            {
                EditorGUILayout.HelpBox("检测通过：表格、原图目录、Low 目录当前对齐。", MessageType.Info);
                EditorGUILayout.EndVertical();
                return;
            }

            showOnlyComparisonRuleResults = EditorGUILayout.ToggleLeft(
                "只显示对比路径资源核对结果",
                showOnlyComparisonRuleResults);

            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField("筛选页签", GUILayout.Width(62));
            hideErrorResults = DrawResultFilterButton("错误", hideErrorResults, new Color(0.75f, 0.24f, 0.24f));
            hideWarningResults = DrawResultFilterButton("警告", hideWarningResults, new Color(0.82f, 0.62f, 0.20f));
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();

            List<ItemIconIssue> visibleIssues = lastResult.Issues
                .Where(x => !showOnlyComparisonRuleResults || IsComparisonRuleIssue(x))
                .Where(x => !hideErrorResults || x.Severity != ItemIconIssueSeverity.Error)
                .Where(x => !hideWarningResults || x.Severity != ItemIconIssueSeverity.Warning)
                .OrderByDescending(x => x.Severity)
                .ThenBy(x => x.Type)
                .ThenBy(x => x.RuleName)
                .ThenBy(x => x.Key)
                .ToList();

            if (showOnlyComparisonRuleResults || hideErrorResults || hideWarningResults)
            {
                EditorGUILayout.LabelField(
                    $"当前过滤后显示：{visibleIssues.Count} / {lastResult.Issues.Count}",
                    EditorStyles.miniLabel);
            }

            if (visibleIssues.Count == 0)
            {
                EditorGUILayout.HelpBox("当前过滤条件下没有可显示的结果。取消对应筛选可查看全部核对内容。", MessageType.Info);
                EditorGUILayout.EndVertical();
                return;
            }

            if (visibleIssues.Count > MaxVisibleIssueCount)
            {
                EditorGUILayout.HelpBox($"当前问题较多，仅显示前 {MaxVisibleIssueCount} 条。完整结果请使用“导出完整报告”。", MessageType.Info);
            }

            resultScrollPos = EditorGUILayout.BeginScrollView(resultScrollPos, GUILayout.MinHeight(180), GUILayout.MaxHeight(420));
            foreach (ItemIconIssue issue in visibleIssues.Take(MaxVisibleIssueCount))
            {
                DrawIssue(issue);
            }
            EditorGUILayout.EndScrollView();
            EditorGUILayout.EndVertical();
        }

        private bool DrawResultFilterButton(string label, bool isHidden, Color selectedColor)
        {
            Color oldColor = GUI.backgroundColor;
            GUI.backgroundColor = isHidden ? selectedColor : new Color(0.45f, 0.45f, 0.45f);

            string text = isHidden ? $"{label}（已隐藏）" : $"{label}（显示中）";
            bool clicked = GUILayout.Button(text, EditorStyles.miniButton, GUILayout.Width(96));

            GUI.backgroundColor = oldColor;
            return clicked ? !isHidden : isHidden;
        }

        private bool IsComparisonRuleIssue(ItemIconIssue issue)
        {
            if (issue == null) return false;
            switch (issue.Type)
            {
                case ItemIconIssueType.MissingBaseFolder:
                case ItemIconIssueType.MissingLowFolder:
                    return true;
                case ItemIconIssueType.TableOnly:
                case ItemIconIssueType.MissingBaseImage:
                case ItemIconIssueType.MissingLowImage:
                case ItemIconIssueType.AssetOnly:
                    return IsIssuePathInsideComparisonRules(issue);
                default:
                    return false;
            }
        }

        private bool IsIssuePathInsideComparisonRules(ItemIconIssue issue)
        {
            string path = issue.TableEntry != null ? issue.TableEntry.IconPath : issue.AssetPath;
            string normalizedPath = NormalizeDisplayPath(path);
            if (string.IsNullOrEmpty(normalizedPath)) return false;

            bool hasFolderInfo = normalizedPath.Contains("/");
            if (!hasFolderInfo)
                return HasComparisonRuleName(issue.RuleName);

            foreach (ItemIconRuleScan scan in lastResult?.RuleScans ?? new List<ItemIconRuleScan>())
            {
                ItemIconComparisonRule rule = scan.Rule;
                if (rule == null) continue;
                if (IsPathInFolder(normalizedPath, rule.baseFolder) || IsPathInFolder(normalizedPath, rule.lowFolder))
                    return true;
            }

            return false;
        }

        private bool HasComparisonRuleName(string ruleName)
        {
            if (string.IsNullOrEmpty(ruleName)) return false;
            return (lastResult?.RuleScans ?? new List<ItemIconRuleScan>()).Any(x =>
                x.Rule != null && string.Equals(x.Rule.name, ruleName, StringComparison.OrdinalIgnoreCase));
        }

        private bool IsPathInFolder(string normalizedPath, string folder)
        {
            string normalizedFolder = NormalizeDisplayPath(folder).TrimEnd('/');
            if (string.IsNullOrEmpty(normalizedFolder)) return false;
            return string.Equals(normalizedPath, normalizedFolder, StringComparison.OrdinalIgnoreCase) ||
                   normalizedPath.StartsWith(normalizedFolder + "/", StringComparison.OrdinalIgnoreCase);
        }

        private string NormalizeDisplayPath(string path)
        {
            return string.IsNullOrEmpty(path) ? "" : path.Trim().Trim('"').Replace('\\', '/').TrimEnd('/');
        }

        private void DrawIssue(ItemIconIssue issue)
        {
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.BeginHorizontal();
            string severity = issue.Severity == ItemIconIssueSeverity.Error ? "错误" :
                issue.Severity == ItemIconIssueSeverity.Warning ? "警告" : "信息";
            EditorGUILayout.LabelField($"[{severity}] {issue.Type}", EditorStyles.boldLabel, GUILayout.Width(150));
            EditorGUILayout.LabelField(issue.Message, EditorStyles.wordWrappedLabel);
            EditorGUILayout.EndHorizontal();

            if (issue.TableEntry != null)
            {
                EditorGUILayout.LabelField(
                    $"{issue.TableEntry.TableName} 第 {issue.TableEntry.RowNumber} 行 | 列: {issue.TableEntry.IconPathColumn} | ID: {issue.TableEntry.ItemId} | 名称: {issue.TableEntry.ItemName} | 图标: {issue.TableEntry.IconPath}",
                    EditorStyles.wordWrappedMiniLabel);
            }

            if (!string.IsNullOrEmpty(issue.AssetPath))
            {
                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.LabelField(issue.AssetPath, EditorStyles.wordWrappedMiniLabel);
                if (GUILayout.Button("定位", EditorStyles.miniButton, GUILayout.Width(42)))
                    PingPath(issue.AssetPath);
                EditorGUILayout.EndHorizontal();
            }
            EditorGUILayout.EndVertical();
        }

        private void RunScan(ItemIconValidatorConfig cfg)
        {
            RunScanAsync(cfg);
        }

        private async void RunScanAsync(ItemIconValidatorConfig cfg)
        {
            if (isScanning) return;

            SyncLegacyTablePath(cfg);
            SaveConfig();

            ItemIconValidatorConfig scanConfig = CloneConfig(cfg);
            ItemIconValidator.EnsureDefaults(scanConfig);
            ItemIconValidatorPathContext pathContext = ItemIconValidator.CreatePathContext(Application.dataPath);

            isScanning = true;
            lastScanRepaintTime = 0d;
            scanStatus = "正在后台扫描 Item 表格与图标...";
            Window?.Repaint();

            ItemIconValidationResult scanResult = null;
            Exception scanException = null;

            try
            {
                scanResult = await Task.Run(() => ItemIconValidator.Scan(scanConfig, pathContext));
            }
            catch (Exception ex)
            {
                scanException = ex;
            }
            finally
            {
                isScanning = false;
                scanStatus = "";
            }

            if (scanException != null)
            {
                Debug.LogError($"[UIProbe] Item 图标检测失败: {scanException}");
                EditorUtility.DisplayDialog("检测失败", $"Item 图标检测失败:\n{scanException.Message}", "确定");
                Window?.Repaint();
                return;
            }

            lastResult = scanResult;

            if (lastResult.TableOnlyCount > 0 && cfg.autoExportTableOnlyRows)
            {
                ItemIconValidator.ExportTableOnlyRows(lastResult, GetExportDirectory());
            }

            ItemIconValidator.MarkScanFinished(cfg, lastResult);
            SaveConfig();
            lastFreshnessCheckTime = -999d;

            if (lastResult.TableOnlyCount > 0 && cfg.showDialogOnTableOnlyRows)
            {
                ShowTableOnlyDialog(lastResult);
            }
            else
            {
                string title = lastResult.HasErrors ? "检测完成：存在缺失" : "检测完成";
                string msg = lastResult.HasErrors
                    ? $"发现 {lastResult.ErrorCount} 个错误、{lastResult.WarningCount} 个警告。请在结果列表查看详情。"
                    : "未发现表格与图标不对齐的问题。";
                EditorUtility.DisplayDialog(title, msg, "确定");
            }

            Window?.Repaint();
        }

        private void ShowTableOnlyDialog(ItemIconValidationResult result)
        {
            var rows = result.Issues
                .Where(x => x.Type == ItemIconIssueType.TableOnly && x.TableEntry != null)
                .Select(x => x.TableEntry)
                .GroupBy(x => $"{x.TablePath}|{x.RowNumber}|{x.IconPathColumn}|{x.IconPath}")
                .Select(x => x.First())
                .OrderBy(x => x.TablePath)
                .ThenBy(x => x.RowNumber)
                .Take(20)
                .ToList();

            string msg = $"检测到 {result.TableOnlyCount} 个“表格已新增但图标资源未补齐”的项。\n";
            if (!string.IsNullOrEmpty(result.ExportedTableOnlyPath))
                msg += $"\n已导出新增项表格：\n{result.ExportedTableOnlyPath}\n";
            msg += "\n前 20 项：\n";
            foreach (ItemIconTableEntry row in rows)
            {
                msg += $"{row.TableName} 行 {row.RowNumber} | {row.IconPathColumn} | {row.ItemId} | {row.ItemName} | {row.IconPath}\n";
            }

            EditorUtility.DisplayDialog("Item 表格新增项提醒", msg, "确定");
        }

        private void ClearScanResult()
        {
            lastResult = null;
            resultScrollPos = Vector2.zero;
            Window?.Repaint();
        }

        private void DrawFolderField(string label, ref string value)
        {
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField(label, GUILayout.Width(62));
            value = EditorGUILayout.TextField(value);
            if (GUILayout.Button("浏览", GUILayout.Width(48)))
            {
                string p = EditorUtility.OpenFolderPanel($"选择{label}", RedGoldPathHelper.ToAbsolutePath(value), "");
                if (!string.IsNullOrEmpty(p))
                    value = RedGoldPathHelper.ToTablePath(p);
            }
            EditorGUILayout.EndHorizontal();
        }

        private string BuildLowFolder(string baseFolder)
        {
            if (string.IsNullOrEmpty(baseFolder)) return "";
            return baseFolder.TrimEnd('/', '\\') + "_Low";
        }

        private void SyncLegacyTablePath(ItemIconValidatorConfig cfg)
        {
            if (cfg == null) return;
            if (cfg.tableSources == null)
                cfg.tableSources = new List<ItemIconTableSource>();
            if (cfg.tableSources.Count == 0)
                ItemIconValidator.AddDefaultTableSources(cfg);

            cfg.tablePaths = cfg.tableSources
                .Where(x => x != null && !string.IsNullOrWhiteSpace(x.path))
                .Select(x => x.path.Trim())
                .ToList();
            if (cfg.tablePaths.Count == 0)
                cfg.tablePaths.Add("Assets/Document/Item.xlsx");

            cfg.tablePath = cfg.tablePaths.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)) ?? "Assets/Document/Item.xlsx";
        }

        private ItemIconValidatorConfig CloneConfig(ItemIconValidatorConfig source)
        {
            var clone = new ItemIconValidatorConfig
            {
                tablePath = source.tablePath,
                tablePaths = source.tablePaths != null ? new List<string>(source.tablePaths) : new List<string>(),
                tableSources = new List<ItemIconTableSource>(),
                includeTableSubfolders = source.includeTableSubfolders,
                iconPathColumn = source.iconPathColumn,
                itemIdColumn = source.itemIdColumn,
                itemNameColumn = source.itemNameColumn,
                firstRowIsHeader = source.firstRowIsHeader,
                compareByFileName = source.compareByFileName,
                imageExtensions = source.imageExtensions,
                warnAssetOnlyRows = source.warnAssetOnlyRows,
                autoExportTableOnlyRows = source.autoExportTableOnlyRows,
                showDialogOnTableOnlyRows = source.showDialogOnTableOnlyRows,
                hasInitializedDefaultRules = source.hasInitializedDefaultRules,
                lastScanTime = source.lastScanTime,
                lastScanTablePath = source.lastScanTablePath,
                lastScanTableWriteTicks = source.lastScanTableWriteTicks,
                lastScanRuleSignature = source.lastScanRuleSignature,
                lastScanHadErrors = source.lastScanHadErrors,
                comparisonRules = new List<ItemIconComparisonRule>()
            };

            if (source.comparisonRules != null)
            {
                foreach (ItemIconComparisonRule rule in source.comparisonRules)
                {
                    if (rule == null) continue;
                    clone.comparisonRules.Add(new ItemIconComparisonRule
                    {
                        name = rule.name,
                        baseFolder = rule.baseFolder,
                        lowFolder = rule.lowFolder,
                        lowFileSuffix = rule.lowFileSuffix,
                        includeSubfolders = rule.includeSubfolders,
                        enabled = rule.enabled
                    });
                }
            }

            if (source.tableSources != null)
            {
                foreach (ItemIconTableSource tableSource in source.tableSources)
                {
                    if (tableSource == null) continue;
                    clone.tableSources.Add(new ItemIconTableSource
                    {
                        path = tableSource.path,
                        iconPathColumn = tableSource.iconPathColumn
                    });
                }
            }

            return clone;
        }

        private string GetExportDirectory()
        {
            string path = Path.Combine(UIProbeStorage.GetCSVExportPath(), "ItemIconChecks");
            Directory.CreateDirectory(path);
            return path;
        }

        private void PingPath(string path)
        {
            string assetPath = path.Replace('\\', '/');
            if (!assetPath.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
                assetPath = RedGoldPathHelper.ToTablePath(assetPath);

            UnityEngine.Object obj = AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(assetPath);
            if (obj != null)
            {
                Selection.activeObject = obj;
                EditorGUIUtility.PingObject(obj);
            }
            else
            {
                string absPath = RedGoldPathHelper.ToAbsolutePath(path);
                if (!string.IsNullOrEmpty(absPath))
                    EditorUtility.RevealInFinder(absPath);
            }
        }

        private void SaveConfig()
        {
            _configService?.Save();
        }
    }
}
