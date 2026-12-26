using System;
using System.IO;
using Forms = System.Windows.Forms;

partial class Widget {
    void LoadSettings() {
        try {
            if (File.Exists(settingsFile)) {
                var saved = json.Deserialize<Settings>(File.ReadAllText(settingsFile));
                if (saved != null && saved.hidden != null) settings = saved;
            }
        } catch (Exception) { status.Text = "设置读取失败"; }
        if (settings.opacity < .4 || settings.opacity > 1) settings.opacity = 1;
        SetTint(settings.opacity);
    }

    // 连续拖动滑块只写一次，退出时也会提交最后一次调整。沿用旧版设置文件和字段。
    void SaveSettings() {
        saveTimer.Stop();
        string temp = settingsFile + ".tmp";
        try {
            Directory.CreateDirectory(state);
            File.WriteAllText(temp, json.Serialize(settings));
            if (File.Exists(settingsFile)) File.Replace(temp, settingsFile, null);
            else File.Move(temp, settingsFile);
        } catch (Exception) {
            tray.ShowBalloonTip(3000, "额度悬浮窗", "设置仅在本次运行生效，请检查状态目录权限。", Forms.ToolTipIcon.Warning);
        }
    }

    int TintPercent { get { return (int)Math.Round(settings.opacity * 100); } }
    string EmptyAccountsText { get { return status.Text.StartsWith("离线") ? "网关离线，等待重连" :
        status.Text.StartsWith("正在") ? "正在读取账号…" : "暂无可显示的账号"; } }

    void ChangeTint(int percent) {
        if (percent == TintPercent) return;
        settings.opacity = percent / 100.0;
        SetTint(settings.opacity);
        saveTimer.Stop();
        saveTimer.Start();
    }

    void ShowAccount(string pin, bool show) {
        if (show) settings.hidden.RemoveAll(id => id == pin);
        else if (!settings.hidden.Contains(pin)) settings.hidden.Add(pin);
        SaveSettings();
        ApplyAccounts(status.Text);
        if (embedded && !barHidden) LocateBars();
    }
}
