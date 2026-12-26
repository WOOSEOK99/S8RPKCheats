using S8.Scripting;

namespace S8SocialSpousePages;

public sealed class SocialSpousePagesMod : ScriptMod
{
    // Prevent hot-reload from leaving dangling vtable detours in the live process.
    public override bool CanReload => false;

    private NativeSocialRecordBridge? bridge;
    private SocialSpousePagerController? controller;
    private string? logPath;

    protected override void OnLoad()
    {
        logPath = Path.Combine(Context.ModDirectory, "social-spouse-pages.log");
        WriteLog("모드 로드 시작 (상관도 배우자 페이지 / s8rpk.social-spouse-pages 0.1.0)");

        World.SessionEnded -= OnSessionEnded;
        World.SessionEnded += OnSessionEnded;
        World.ProtagonistChanged -= OnProtagonistChanged;
        World.ProtagonistChanged += OnProtagonistChanged;

        bridge = new NativeSocialRecordBridge();
        controller = new SocialSpousePagerController(bridge, WriteLog);
        if (!bridge.Install(controller, WriteLog))
            WriteLog("초기화 실패: 상관도 배우자 페이지 훅을 활성화하지 못했습니다.");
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
