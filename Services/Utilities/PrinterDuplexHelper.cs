#if WINDOWS
using System.Runtime.InteropServices;
using System.Text;

namespace NewCosmos.Services.Utilities;

/// <summary>
/// 打印机双面临时设置辅助类（Windows）。
/// 通过 DocumentProperties 读取完整 DEVMODE（含驱动私有数据），临时改写打印机默认双面设置，
/// 打印结束后由 <see cref="PrinterDuplexHelper.Lease.Dispose"/> 恢复原值。
///
/// 注意：GetPrinter / DocumentProperties 返回的是 Unicode 版 DEVMODEW。
/// 这里一律按原生偏移读写原始缓冲区，不再把 DEVMODE 封送成托管结构——
/// 历史实现因缺少 CharSet.Unicode 被按 ANSI 封送，dmDuplex 落在错误偏移（62 而非 94），
/// 导致双面设置完全没有写入打印机。
/// </summary>
internal static class PrinterDuplexHelper
{
    private const int DM_DUPLEX = 0x1000;

    private const short DMDUP_SIMPLEX = 1;
    private const short DMDUP_VERTICAL = 2;
    private const short DMDUP_HORIZONTAL = 3;

    private const int DM_IN_BUFFER = 8;
    private const int DM_OUT_BUFFER = 2;

    // DEVMODEW 公共部分固定偏移（32/64 位一致，sizeof(DEVMODEW)=220）
    private const int DEVMODE_DM_FIELDS_OFFSET = 72;
    private const int DEVMODE_DM_DUPLEX_OFFSET = 94;
    private const int DEVMODE_MIN_SIZE = 96;

    private const int PRINTER_ACCESS_USE = 0x00000008;
    private const int PRINTER_ACCESS_ADMINISTER = 0x00000004;
    private const int READ_CONTROL = 0x00020000;
    private const int PRINTER_ALL_ACCESS = 0x000F000C;

    private const int ERROR_INSUFFICIENT_BUFFER = 122;

    private const uint WM_DEVMODECHANGE = 0x001B;
    private const uint SMTO_ABORTIFHUNG = 0x0002;
    private static readonly IntPtr HWND_BROADCAST = new(0xFFFF);

    /// <summary>
    /// 不同打印机/权限模型对 SetPrinter 所需访问权限不同：
    /// 先按微软样例用完全访问，失败再退回「管理 + 使用」「读控制 + 使用」。
    /// </summary>
    private static readonly int[] AccessCandidates =
    [
        PRINTER_ALL_ACCESS,
        PRINTER_ACCESS_ADMINISTER | PRINTER_ACCESS_USE,
        READ_CONTROL | PRINTER_ACCESS_USE
    ];

    /// <summary>
    /// 进程内串行闸：打印机默认设置是全局状态，「改默认值 → 打印 → 恢复」整段必须互斥。
    /// </summary>
    private static readonly SemaphoreSlim ScopeGate = new(1, 1);

    #region Win32 互操作

    [DllImport("winspool.drv", EntryPoint = "OpenPrinterW", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool OpenPrinter(string pPrinterName, out IntPtr phPrinter, ref PRINTER_DEFAULTS pDefault);

    [DllImport("winspool.drv", EntryPoint = "ClosePrinter", SetLastError = true)]
    private static extern bool ClosePrinter(IntPtr hPrinter);

    [DllImport("winspool.drv", EntryPoint = "GetPrinterW", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool GetPrinter(IntPtr hPrinter, int dwLevel, IntPtr pPrinter, int cbBuf, out int pcbNeeded);

    [DllImport("winspool.drv", EntryPoint = "SetPrinterW", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool SetPrinter(IntPtr hPrinter, int dwLevel, IntPtr pPrinter, int dwCommand);

    [DllImport("winspool.drv", EntryPoint = "DocumentPropertiesW", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern int DocumentProperties(
        IntPtr hwnd,
        IntPtr hPrinter,
        string pDeviceName,
        IntPtr pDevModeOutput,
        IntPtr pDevModeInput,
        int fMode);

    [DllImport("winspool.drv", EntryPoint = "GetDefaultPrinterW", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool GetDefaultPrinter(StringBuilder? pszBuffer, ref int pcchBuffer);

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeout(
        IntPtr hWnd,
        uint msg,
        IntPtr wParam,
        string lParam,
        uint fuFlags,
        uint uTimeout,
        out IntPtr lpdwResult);

    [StructLayout(LayoutKind.Sequential)]
    private struct PRINTER_DEFAULTS
    {
        public IntPtr pDatatype;
        public IntPtr pDevMode;
        public int DesiredAccess;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PRINTER_INFO_2
    {
        public IntPtr pServerName;
        public IntPtr pPrinterName;
        public IntPtr pShareName;
        public IntPtr pPortName;
        public IntPtr pDriverName;
        public IntPtr pComment;
        public IntPtr pLocation;
        public IntPtr pDevMode;
        public IntPtr pSepFile;
        public IntPtr pPrintProcessor;
        public IntPtr pDatatype;
        public IntPtr pParameters;
        public IntPtr pSecurityDescriptor;
        public int Attributes;
        public int Priority;
        public int DefaultPriority;
        public int StartTime;
        public int UntilTime;
        public int Status;
        public int cJobs;
        public int AveragePPM;
    }

    #endregion

    #region 对外入口

    /// <summary>取系统默认打印机名称；失败返回 null。</summary>
    public static string? GetDefaultPrinterName()
    {
        var chars = 0;
        _ = GetDefaultPrinter(null, ref chars);
        if (chars <= 0)
            return null;

        var buffer = new StringBuilder(chars);
        if (!GetDefaultPrinter(buffer, ref chars))
            return null;

        var name = buffer.ToString();
        return string.IsNullOrWhiteSpace(name) ? null : name;
    }

    /// <summary>
    /// 取打印机端口名（用于兼容 Word/Excel 的 ActivePrinter「打印机名 on 端口名」写法）。
    /// 取不到返回 null，不阻断打印。
    /// </summary>
    public static string? GetPrinterPort(string printerName)
    {
        if (string.IsNullOrWhiteSpace(printerName))
            return null;

        var hPrinter = IntPtr.Zero;
        var pInfo = IntPtr.Zero;
        try
        {
            if (!TryOpenPrinter(printerName.Trim(), PRINTER_ACCESS_USE, out hPrinter, out _))
                return null;

            _ = GetPrinter(hPrinter, 2, IntPtr.Zero, 0, out var needed);
            if (needed <= 0)
                return null;

            pInfo = Marshal.AllocHGlobal(needed);
            if (!GetPrinter(hPrinter, 2, pInfo, needed, out _))
                return null;

            var info = Marshal.PtrToStructure<PRINTER_INFO_2>(pInfo);
            return info.pPortName == IntPtr.Zero ? null : Marshal.PtrToStringUni(info.pPortName);
        }
        finally
        {
            if (pInfo != IntPtr.Zero)
                Marshal.FreeHGlobal(pInfo);
            if (hPrinter != IntPtr.Zero)
                ClosePrinter(hPrinter);
        }
    }

    /// <summary>
    /// 为一次打印临时把打印机默认双面设置改成 <paramref name="duplex"/>。
    /// 始终返回租约：调用方必须 Dispose 才会释放互斥闸并（如已改动）恢复原设置。
    /// 失败抛 <see cref="InvalidOperationException"/> / <see cref="NotSupportedException"/>，由调用方转为用户可读错误。
    /// </summary>
    public static Lease ApplyDuplex(string printerName, bool duplex)
    {
        if (string.IsNullOrWhiteSpace(printerName))
            throw new InvalidOperationException("未指定目标打印机");

        var name = printerName.Trim();
        ScopeGate.Wait();
        var gateHeld = true;

        try
        {
            var errors = new List<string>();

            foreach (var access in AccessCandidates)
            {
                if (!TryOpenPrinter(name, access, out var hPrinter, out var openError))
                {
                    errors.Add($"打开打印机失败（访问权限 0x{access:X}，Win32 {openError}）");
                    continue;
                }

                var pDevMode = IntPtr.Zero;
                try
                {
                    if (!TryReadDefaultDevMode(hPrinter, name, out pDevMode, out var devModeSize, out var readError))
                    {
                        errors.Add($"读取打印机默认设置失败（Win32 {readError}）");
                        continue;
                    }

                    var currentDuplex = ReadDuplex(pDevMode);
                    if (MatchesRequested(currentDuplex, duplex))
                    {
                        // 当前默认值已是目标模式：无需修改，但仍持有 ScopeGate 直到打印结束，
                        // 避免同进程内其他打印任务在此期间改动默认值。
                        var lease = new Lease(ScopeGate, hPrinter, name, originalDevMode: null, devModeSize, changed: false);
                        gateHeld = false;
                        hPrinter = IntPtr.Zero;
                        return lease;
                    }

                    var fields = Marshal.ReadInt32(pDevMode, DEVMODE_DM_FIELDS_OFFSET);
                    if ((fields & DM_DUPLEX) == 0)
                        throw new NotSupportedException($"打印机驱动 [{name}] 未声明支持双面切换（dmFields 无 DM_DUPLEX）");

                    var originalBytes = new byte[devModeSize];
                    Marshal.Copy(pDevMode, originalBytes, 0, devModeSize);

                    Marshal.WriteInt32(pDevMode, DEVMODE_DM_FIELDS_OFFSET, fields | DM_DUPLEX);
                    Marshal.WriteInt16(pDevMode, DEVMODE_DM_DUPLEX_OFFSET, (short)(duplex ? DMDUP_VERTICAL : DMDUP_SIMPLEX));

                    var mergeResult = DocumentProperties(
                        IntPtr.Zero, hPrinter, name, pDevMode, pDevMode, DM_IN_BUFFER | DM_OUT_BUFFER);
                    if (mergeResult < 0)
                    {
                        errors.Add($"驱动合并 DEVMODE 失败（Win32 {Marshal.GetLastWin32Error()}）");
                        continue;
                    }

                    if (!MatchesRequested(ReadDuplex(pDevMode), duplex))
                    {
                        errors.Add($"驱动未接受{(duplex ? "双面" : "单面")}设置");
                        continue;
                    }

                    if (!TryWritePrinterDevMode(hPrinter, name, pDevMode, out var writeError))
                    {
                        errors.Add($"写入打印机默认设置失败（Win32 {writeError}）");
                        continue;
                    }

                    // 回读校验：部分驱动 SetPrinter 返回成功但实际未生效。
                    if (!TryReadDefaultDevMode(hPrinter, name, out var pVerify, out _, out var verifyError))
                    {
                        RestoreOriginal(hPrinter, name, originalBytes);
                        errors.Add($"回读打印机默认设置失败（Win32 {verifyError}）");
                        continue;
                    }

                    short verifyDuplex;
                    try
                    {
                        verifyDuplex = ReadDuplex(pVerify);
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(pVerify);
                    }

                    if (!MatchesRequested(verifyDuplex, duplex))
                    {
                        RestoreOriginal(hPrinter, name, originalBytes);
                        errors.Add($"驱动未接受{(duplex ? "双面" : "单面")}设置（回读值={verifyDuplex}）");
                        continue;
                    }

                    var changedLease = new Lease(ScopeGate, hPrinter, name, originalBytes, devModeSize, changed: true);
                    gateHeld = false;
                    hPrinter = IntPtr.Zero;
                    return changedLease;
                }
                finally
                {
                    if (pDevMode != IntPtr.Zero)
                        Marshal.FreeHGlobal(pDevMode);
                    if (hPrinter != IntPtr.Zero)
                        ClosePrinter(hPrinter);
                }
            }

            throw new InvalidOperationException(errors.Count > 0
                ? string.Join("；", errors.Distinct())
                : "无法修改打印机默认设置");
        }
        finally
        {
            if (gateHeld)
                ScopeGate.Release();
        }
    }

    #endregion

    #region 内部实现

    private static bool TryOpenPrinter(string printerName, int desiredAccess, out IntPtr hPrinter, out int error)
    {
        var defaults = new PRINTER_DEFAULTS
        {
            pDatatype = IntPtr.Zero,
            pDevMode = IntPtr.Zero,
            DesiredAccess = desiredAccess
        };

        if (OpenPrinter(printerName, out hPrinter, ref defaults))
        {
            error = 0;
            return true;
        }

        error = Marshal.GetLastWin32Error();
        hPrinter = IntPtr.Zero;
        return false;
    }

    /// <summary>用 DocumentProperties 申请驱动所需大小的完整 DEVMODE 缓冲区并读入当前默认值。</summary>
    private static bool TryReadDefaultDevMode(
        IntPtr hPrinter,
        string printerName,
        out IntPtr pDevMode,
        out int devModeSize,
        out int error)
    {
        pDevMode = IntPtr.Zero;
        error = 0;

        devModeSize = DocumentProperties(IntPtr.Zero, hPrinter, printerName, IntPtr.Zero, IntPtr.Zero, 0);
        if (devModeSize < DEVMODE_MIN_SIZE)
        {
            error = Marshal.GetLastWin32Error();
            if (error == 0)
                error = devModeSize;
            return false;
        }

        var buffer = Marshal.AllocHGlobal(devModeSize);
        try
        {
            var result = DocumentProperties(
                IntPtr.Zero, hPrinter, printerName, buffer, IntPtr.Zero, DM_OUT_BUFFER);
            if (result < 0)
            {
                error = Marshal.GetLastWin32Error();
                Marshal.FreeHGlobal(buffer);
                return false;
            }

            pDevMode = buffer;
            return true;
        }
        catch
        {
            Marshal.FreeHGlobal(buffer);
            throw;
        }
    }

    /// <summary>把完整 DEVMODE 缓冲区挂到 PRINTER_INFO_2 上，用 SetPrinter(level 2) 写回并广播变更。</summary>
    private static bool TryWritePrinterDevMode(IntPtr hPrinter, string printerName, IntPtr pDevMode, out int error)
    {
        error = 0;

        _ = GetPrinter(hPrinter, 2, IntPtr.Zero, 0, out var needed);
        var firstError = Marshal.GetLastWin32Error();
        if (needed <= 0)
        {
            error = firstError;
            return false;
        }

        var pInfo = Marshal.AllocHGlobal(needed);
        try
        {
            if (!GetPrinter(hPrinter, 2, pInfo, needed, out _))
            {
                error = Marshal.GetLastWin32Error();
                return false;
            }

            var info = Marshal.PtrToStructure<PRINTER_INFO_2>(pInfo);
            info.pDevMode = pDevMode;
            info.pSecurityDescriptor = IntPtr.Zero;
            Marshal.StructureToPtr(info, pInfo, false);

            if (!SetPrinter(hPrinter, 2, pInfo, 0))
            {
                error = Marshal.GetLastWin32Error();
                return false;
            }

            BroadcastDevModeChange(printerName);
            return true;
        }
        finally
        {
            Marshal.FreeHGlobal(pInfo);
        }
    }

    private static void RestoreOriginal(IntPtr hPrinter, string printerName, byte[] originalBytes)
    {
        if (originalBytes.Length <= 0)
            return;

        var pOriginal = Marshal.AllocHGlobal(originalBytes.Length);
        try
        {
            Marshal.Copy(originalBytes, 0, pOriginal, originalBytes.Length);
            if (!TryWritePrinterDevMode(hPrinter, printerName, pOriginal, out var error))
            {
                Serilog.Log.Error(
                    "[PrinterDuplexHelper] 回滚打印机默认设置失败: Printer={Printer}, Win32={Error}",
                    printerName, error);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(pOriginal);
        }
    }

    private static void BroadcastDevModeChange(string printerName)
    {
        try
        {
            SendMessageTimeout(
                HWND_BROADCAST, WM_DEVMODECHANGE, IntPtr.Zero, printerName,
                SMTO_ABORTIFHUNG, 1000, out _);
        }
        catch (Exception ex)
        {
            // 广播只用于通知其他程序刷新缓存，失败不影响当前任务。
            Serilog.Log.Debug(ex, "[PrinterDuplexHelper] 广播 WM_DEVMODECHANGE 失败: Printer={Printer}", printerName);
        }
    }

    private static short ReadDuplex(IntPtr pDevMode)
        => Marshal.ReadInt16(pDevMode, DEVMODE_DM_DUPLEX_OFFSET);

    /// <summary>DMDUP_HORIZONTAL(3) 同样是双面，不能因为驱动把 VERTICAL 归一成 HORIZONTAL 就判失败。</summary>
    private static bool MatchesRequested(short current, bool duplex)
        => duplex
            ? current is DMDUP_VERTICAL or DMDUP_HORIZONTAL
            : current == DMDUP_SIMPLEX;

    #endregion

    /// <summary>
    /// 一次打印的双面覆盖租约：持有打印机句柄与进程内互斥闸，Dispose 时恢复原 DEVMODE 并释放。
    /// </summary>
    internal sealed class Lease : IDisposable
    {
        private readonly SemaphoreSlim _gate;
        private readonly string _printerName;
        private readonly byte[]? _originalDevMode;
        private readonly int _devModeSize;
        private IntPtr _hPrinter;
        private int _disposed;

        /// <summary>本次是否真的改动了打印机默认值（= 需要让池化 Office 实例按新默认重启）。</summary>
        public bool Changed { get; }

        public string PrinterName => _printerName;

        internal Lease(
            SemaphoreSlim gate,
            IntPtr hPrinter,
            string printerName,
            byte[]? originalDevMode,
            int devModeSize,
            bool changed)
        {
            _gate = gate;
            _hPrinter = hPrinter;
            _printerName = printerName;
            _originalDevMode = originalDevMode;
            _devModeSize = devModeSize;
            Changed = changed;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            try
            {
                if (Changed && _hPrinter != IntPtr.Zero && _originalDevMode != null)
                {
                    var pOriginal = Marshal.AllocHGlobal(_devModeSize);
                    try
                    {
                        Marshal.Copy(_originalDevMode, 0, pOriginal, _devModeSize);
                        if (!TryWritePrinterDevMode(_hPrinter, _printerName, pOriginal, out var error))
                        {
                            Serilog.Log.Error(
                                "[PrinterDuplexHelper] 恢复打印机默认双面设置失败: Printer={Printer}, Win32={Error}",
                                _printerName, error);
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(pOriginal);
                    }
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "[PrinterDuplexHelper] 恢复打印机默认双面设置异常: Printer={Printer}", _printerName);
            }
            finally
            {
                var handle = Interlocked.Exchange(ref _hPrinter, IntPtr.Zero);
                if (handle != IntPtr.Zero)
                    ClosePrinter(handle);
                _gate.Release();
            }
        }
    }
}
#endif
