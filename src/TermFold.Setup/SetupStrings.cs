using System.Globalization;

namespace TermFold.Setup;

internal static class SetupStrings
{
    public static string CurrentLanguage { get; private set; } = DetectLanguage();

    public static string LanguageBadge => CurrentLanguage switch
    {
        "zh-TW" => "繁",
        "zh-CN" => "简",
        _ => "EN"
    };

    public static void CycleLanguage()
    {
        CurrentLanguage = CurrentLanguage switch
        {
            "en" => "zh-TW",
            "zh-TW" => "zh-CN",
            _ => "en"
        };
    }

    private static string DetectLanguage()
    {
        foreach (var cultureName in new[] { CultureInfo.CurrentUICulture.Name, CultureInfo.CurrentCulture.Name })
        {
            if (TryMapChineseLanguage(cultureName, out var mapped))
                return mapped;
        }

        try
        {
            var region = RegionInfo.CurrentRegion.TwoLetterISORegionName;
            if (region.Equals("TW", StringComparison.OrdinalIgnoreCase)
                || region.Equals("HK", StringComparison.OrdinalIgnoreCase)
                || region.Equals("MO", StringComparison.OrdinalIgnoreCase))
                return "zh-TW";
            if (region.Equals("CN", StringComparison.OrdinalIgnoreCase))
                return "zh-CN";
        }
        catch { }

        return "en";
    }

    private static bool TryMapChineseLanguage(string name, out string mapped)
    {
        if (name.StartsWith("zh-TW", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("zh-HK", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("zh-MO", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Hant", StringComparison.OrdinalIgnoreCase))
        {
            mapped = "zh-TW";
            return true;
        }
        if (name.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
        {
            mapped = "zh-CN";
            return true;
        }
        mapped = "";
        return false;
    }

    public static string T(string key) => CurrentLanguage switch
    {
        "zh-TW" => key switch
        {
            "App.Title" => "TermFold 安裝程式",
            "App.UninstallTitle" => "解除安裝 TermFold",
            "App.Subtitle" => "多專案終端工作台",
            "Welcome.DirLabel" => "安裝位置",
            "Welcome.Browse" => "瀏覽…",
            "Welcome.DesktopIcon" => "建立桌面捷徑",
            "Welcome.AddPath" => "將 termfold 命令列工具加入使用者 PATH",
            "Welcome.ContextMenu" => "將「在 TermFold 中開啟」加入檔案總管右鍵選單",
            "Explorer.MenuLabel" => "在 TermFold 中開啟",
            "Welcome.Install" => "立即安裝",
            "Welcome.Cancel" => "取消",
            "Uninstall.Prompt" => "確定要從此電腦移除 TermFold 嗎？",
            "Uninstall.Note" => "您的工作區設定與專案紀錄會保留在使用者資料夾中。",
            "Uninstall.Confirm" => "解除安裝",
            "Step.Stopping" => "正在檢查 TermFold 是否已結束…",
            "Error.UnsafeDirectory" => "無法確認此安裝位置。請安裝到空目錄，或使用已登記的 TermFold 解除安裝程式。",
            "Error.InUse" => "TermFold 仍在執行。請先儲存工作，結束所有終端機工作階段並完全退出 TermFold，然後重試。取消可保留目前的工作階段。",
            "Step.Preparing" => "正在準備安裝目錄…",
            "Step.Extracting" => "正在寫入應用程式檔案…",
            "Step.Integrating" => "正在建立捷徑與環境設定…",
            "Step.CleaningSystem" => "正在移除捷徑與系統登錄項目…",
            "Step.RemovingFiles" => "正在清理應用程式檔案…",
            "Step.Done" => "安裝完成",
            "Step.Uninstalled" => "已完整移除 TermFold",
            "Done.Launch" => "立即啟動 TermFold",
            "Done.Finish" => "完成",
            "Error.NoPayload" => "找不到內嵌的安裝封裝資料，請重新下載安裝程式。",
            "Error.Title" => "安裝發生錯誤",
            "Error.Close" => "關閉",
            _ => key
        },
        "zh-CN" => key switch
        {
            "App.Title" => "TermFold 安装程序",
            "App.UninstallTitle" => "卸载 TermFold",
            "App.Subtitle" => "多项目终端工作台",
            "Welcome.DirLabel" => "安装位置",
            "Welcome.Browse" => "浏览…",
            "Welcome.DesktopIcon" => "创建桌面快捷方式",
            "Welcome.AddPath" => "将 termfold 命令行工具加入当前用户 PATH",
            "Welcome.ContextMenu" => "将“在 TermFold 中打开”添加到资源管理器右键菜单",
            "Explorer.MenuLabel" => "在 TermFold 中打开",
            "Welcome.Install" => "立即安装",
            "Welcome.Cancel" => "取消",
            "Uninstall.Prompt" => "确定要从此计算机移除 TermFold 吗？",
            "Uninstall.Note" => "您的工作区配置与项目记录会保留在用户数据目录中。",
            "Uninstall.Confirm" => "卸载",
            "Step.Stopping" => "正在检查 TermFold 是否已退出…",
            "Error.UnsafeDirectory" => "无法确认此安装位置。请安装到空目录，或使用已登记的 TermFold 卸载程序。",
            "Error.InUse" => "TermFold 仍在运行。请先保存工作，结束所有终端会话并完全退出 TermFold，然后重试。取消可保留当前会话。",
            "Step.Preparing" => "正在准备安装目录…",
            "Step.Extracting" => "正在写入应用程序文件…",
            "Step.Integrating" => "正在创建快捷方式与环境配置…",
            "Step.CleaningSystem" => "正在移除快捷方式与系统注册表项…",
            "Step.RemovingFiles" => "正在清理应用程序文件…",
            "Step.Done" => "安装完成",
            "Step.Uninstalled" => "已完整移除 TermFold",
            "Done.Launch" => "立即启动 TermFold",
            "Done.Finish" => "完成",
            "Error.NoPayload" => "未找到内嵌的安装包数据，请重新下载安装程序。",
            "Error.Title" => "安装出错",
            "Error.Close" => "关闭",
            _ => key
        },
        _ => key switch
        {
            "App.Title" => "TermFold Setup",
            "App.UninstallTitle" => "Uninstall TermFold",
            "App.Subtitle" => "Multi-project terminal workspace",
            "Welcome.DirLabel" => "Install location",
            "Welcome.Browse" => "Browse…",
            "Welcome.DesktopIcon" => "Create a desktop shortcut",
            "Welcome.AddPath" => "Add termfold CLI to user PATH",
            "Welcome.ContextMenu" => "Add \"Open in TermFold\" to Explorer context menu",
            "Explorer.MenuLabel" => "Open in TermFold",
            "Welcome.Install" => "Install",
            "Welcome.Cancel" => "Cancel",
            "Uninstall.Prompt" => "Remove TermFold from this computer?",
            "Uninstall.Note" => "Your workspace settings and project history are preserved.",
            "Uninstall.Confirm" => "Uninstall",
            "Step.Stopping" => "Checking whether TermFold has exited…",
            "Error.UnsafeDirectory" => "Unrecognized installation. Choose an empty folder or run the registered TermFold uninstaller.",
            "Error.InUse" => "TermFold is still running. Save your work, end all terminal sessions and quit TermFold completely, then retry. Cancel to keep your sessions running.",
            "Step.Preparing" => "Preparing installation directory…",
            "Step.Extracting" => "Extracting application files…",
            "Step.Integrating" => "Creating shortcuts and PATH entries…",
            "Step.CleaningSystem" => "Removing shortcuts and registry entries…",
            "Step.RemovingFiles" => "Removing application files…",
            "Step.Done" => "Installation complete",
            "Step.Uninstalled" => "TermFold has been removed",
            "Done.Launch" => "Launch TermFold",
            "Done.Finish" => "Finish",
            "Error.NoPayload" => "Embedded setup payload was not found. Please re-download the installer.",
            "Error.Title" => "Setup Error",
            "Error.Close" => "Close",
            _ => key
        }
    };
}
