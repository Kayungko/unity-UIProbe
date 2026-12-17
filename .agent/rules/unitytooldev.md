---
trigger: always_on
---

1.不需要手动创建.meta文件 此类型文件由unity引擎自动生成。
2.任何回答都使用中文。
3. 使用隔离 Unity 工程导出发布包。仅将 UIProbe 下的 .cs 源码放入 Assets/Editor/unity-UIProbe/UIProbe，使用 Pipeline 确认编译通过。
4. 使用 PowerShell 7 运行 ./Export-Hub.ps1 -Project <工程根目录> -Output <工程和仓库之外的已有目录> -Pipeline <upipe路径>。脚本检查脚本清单和哈希，通过 Pipeline 导出 unitypackage，再生成 HUB 的 ZIP 和校验文件。
5. 发布产物只放在外部发布目录。仓库和 Unity 工程中禁止保存 ReleasePackages、安装包、校验文件和备份。
