using S8.Scripting;

namespace S8MapTreasureInfo;

public sealed class MapTreasureInfoMod : ScriptMod
{
    // Prevent hot-reload from leaving dangling vtable detours in the live process.
    public override bool CanReload => false;

    private NativeMapTreasureBridge? bridge;
    private TreasureDetailWindow? detailWindow;
    private CitySummaryTreasureController? summaryController;
    private SubMenuTreasureController? subMenuController;
    private string? logPath;

    protected override void OnLoad()
    {
        logPath = Path.Combine(Context.ModDirectory, "map-treasure-info.log");
        WriteLog("모드 로드 시작 (지도 도시 명품정보 / s8rpk.map-treasure-info 0.1.0)");

        World.SessionEnded -= OnSessionEnded;
        World.SessionEnded += OnSessionEnded;
        World.ProtagonistChanged -= OnProtagonistChanged;
        World.ProtagonistChanged += OnProtagonistChanged;

        bridge = new NativeMapTreasureBridge();
        var reader = new TreasureDataReader(bridge);
        detailWindow = new TreasureDetailWindow(WriteLog);
        summaryController = new CitySummaryTreasureController(bridge, reader, WriteLog);
        subMenuController = new SubMenuTreasureController(bridge, reader, detailWindow, WriteLog);

        if (!bridge.Install(summaryController, subMenuController, WriteLog))
            WriteLog("초기화 실패: 지도 도시 명품정보 훅을 활성화하지 못했습니다.");
    }

    protected override void OnDisabled() => TearDown("비활성화");

    protected override void OnUnload() => TearDown("언로드");

    private void OnSessionEnded(ulong sessionId) => ResetSession();

    private void OnProtagonistChanged(GameObject? protagonist) => ResetSession();

    private void ResetSession()
    {
        detailWindow?.Close();
        summaryController?.OnSessionEnded();
        subMenuController?.OnSessionEnded();
    }

    private void TearDown(string reason)
    {
        World.SessionEnded -= OnSessionEnded;
        World.ProtagonistChanged -= OnProtagonistChanged;

        if (detailWindow != null)
        {
            detailWindow.Close();
        }

        if (bridge != null)
        {
            bridge.Uninstall();
            bridge = null;
        }

        summaryController = null;
        subMenuController = null;

        if (detailWindow != null)
        {
            detailWindow.Dispose();
            detailWindow = null;
        }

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
