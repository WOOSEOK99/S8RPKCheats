using S8.Scripting;

namespace S8FameEditor;

public sealed class FameEditorMod : ScriptMod
{
    // Prevent hot-reload from leaving dangling vtable detours in the live process.
    public override bool CanReload => false;

    private NativeFameBridge? bridge;
    private FamePanelController? controller;
    private string? logPath;

    protected override void OnLoad()
    {
        logPath = Path.Combine(Context.ModDirectory, "fame-editor.log");
        WriteLog("모드 로드 시작 (무장정보 편집 / s8rpk.fame-editor 0.2.0)");

        World.SessionEnded -= OnSessionEnded;
        World.SessionEnded += OnSessionEnded;
        World.ProtagonistChanged -= OnProtagonistChanged;
        World.ProtagonistChanged += OnProtagonistChanged;

        bridge = new NativeFameBridge();
        controller = new FamePanelController(bridge, GetProtagonistOfficerId, WriteLog);
        if (!bridge.Install(controller, WriteLog))
            WriteLog("초기화 실패: 무장정보 편집 훅을 활성화하지 못했습니다.");
    }

    protected override void OnDisabled() => TearDown("비활성화");

    protected override void OnUnload() => TearDown("언로드");

    private void OnSessionEnded(ulong sessionId)
    {
        controller?.OnSessionEnded();
    }

    private void OnProtagonistChanged(GameObject protagonist)
    {
        controller?.OnSessionEnded();
    }

    private ushort GetProtagonistOfficerId()
    {
        try { return World.Protagonist?.GetComponent<OfficerComponent>()?.Id ?? 0; }
        catch { return 0; }
    }

    private void TearDown(string reason)
    {
        World.SessionEnded -= OnSessionEnded;
        World.ProtagonistChanged -= OnProtagonistChanged;
        if (bridge != null)
        {
            bridge.Uninstall();
            bridge = null;
        }
        controller = null;
        WriteLog($"모드 {reason} 완료");
    }

    private void WriteLog(string message)
    {
        try
        {
            if (string.IsNullOrEmpty(logPath))
                return;

            File.AppendAllText(logPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}");
        }
        catch
        {
        }
    }
}
