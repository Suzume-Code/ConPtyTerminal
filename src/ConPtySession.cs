using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace ConPty
{
    internal sealed class ConPtySession : IDisposable
    {
        private IntPtr _hPC = IntPtr.Zero;
        private IntPtr _attrList = IntPtr.Zero;
        private NativeMethods.PROCESS_INFORMATION _pi;

        private SafeFileHandle _inputWriteHandle;
        private SafeFileHandle _outputReadHandle;
        private FileStream _inputStream;
        private FileStream _outputStream;

        private readonly object _writeLock = new object();
        private readonly object _disposeLock = new object();

        private Thread _readThread;
        private volatile bool _stopping;
        private bool _started;
        private bool _disposed;

        public event Action<byte[], int> OutputReceived;
        public event Action<int> ProcessExited;

        public int ProcessId
        {
            get { return _pi.dwProcessId; }
        }

        public void Start(string commandLine, short cols, short rows)
        {
            if (string.IsNullOrWhiteSpace(commandLine))
                throw new ArgumentException("commandLine is empty.");

            lock (_disposeLock)
            {
                if (_started)
                    throw new InvalidOperationException("Session has already started.");
                if (_disposed)
                    throw new ObjectDisposedException("ConPtySession");

                _started = true;
            }

            IntPtr inputRead = IntPtr.Zero;
            IntPtr inputWrite = IntPtr.Zero;
            IntPtr outputRead = IntPtr.Zero;
            IntPtr outputWrite = IntPtr.Zero;
            IntPtr attrSize = IntPtr.Zero;
            bool attrInitialized = false;

            try
            {
                NativeMethods.SECURITY_ATTRIBUTES sa =
                    new NativeMethods.SECURITY_ATTRIBUTES();
                sa.nLength = Marshal.SizeOf(typeof(NativeMethods.SECURITY_ATTRIBUTES));
                sa.bInheritHandle = 0;

                if (!NativeMethods.CreatePipe(
                    out inputRead, out inputWrite, ref sa, 0))
                    ThrowLastWin32("CreatePipe(input)");

                if (!NativeMethods.CreatePipe(
                    out outputRead, out outputWrite, ref sa, 0))
                    ThrowLastWin32("CreatePipe(output)");

                int hr = NativeMethods.CreatePseudoConsole(
                    new NativeMethods.COORD(cols, rows),
                    inputRead,
                    outputWrite,
                    0,
                    out _hPC);

                // ConPTY に渡した側のハンドルは親側で閉じる。
                CloseRawHandle(ref inputRead);
                CloseRawHandle(ref outputWrite);

                if (hr != NativeMethods.S_OK)
                    throw new InvalidOperationException(
                        "CreatePseudoConsole failed: HRESULT=0x" + hr.ToString("X8"));

                _inputWriteHandle = new SafeFileHandle(inputWrite, true);
                inputWrite = IntPtr.Zero;

                _outputReadHandle = new SafeFileHandle(outputRead, true);
                outputRead = IntPtr.Zero;

                // ConPTY のパイプは同期 I/O として扱う。
                _inputStream = new FileStream(
                    _inputWriteHandle, FileAccess.Write, 4096, false);
                _outputStream = new FileStream(
                    _outputReadHandle, FileAccess.Read, 4096, false);

                // 属性リストの必要サイズを取得する。最初の呼び出しは
                // サイズ照会のため失敗するのが通常。
                NativeMethods.InitializeProcThreadAttributeList(
                    IntPtr.Zero, 1, 0, ref attrSize);

                if (attrSize == IntPtr.Zero)
                    ThrowLastWin32("InitializeProcThreadAttributeList(size)");

                _attrList = Marshal.AllocHGlobal(attrSize);

                if (!NativeMethods.InitializeProcThreadAttributeList(
                    _attrList, 1, 0, ref attrSize))
                    ThrowLastWin32("InitializeProcThreadAttributeList");

                attrInitialized = true;

                // PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE の lpValue には
                // HPCON の値そのものを渡す（HPCON のサイズはポインターサイズ）。
                if (!NativeMethods.UpdateProcThreadAttribute(
                    _attrList,
                    0,
                    NativeMethods.PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE,
                    _hPC,
                    new IntPtr(IntPtr.Size),
                    IntPtr.Zero,
                    IntPtr.Zero))
                    ThrowLastWin32("UpdateProcThreadAttribute");

                NativeMethods.STARTUPINFOEX si =
                    new NativeMethods.STARTUPINFOEX();
                si.StartupInfo.cb =
                    Marshal.SizeOf(typeof(NativeMethods.STARTUPINFOEX));
                si.lpAttributeList = _attrList;

                NativeMethods.PROCESS_INFORMATION pi;
                StringBuilder mutableCommandLine = new StringBuilder(commandLine);

                bool created = NativeMethods.CreateProcess(
                    null,
                    mutableCommandLine,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    false,
                    NativeMethods.EXTENDED_STARTUPINFO_PRESENT |
                    NativeMethods.CREATE_UNICODE_ENVIRONMENT,
                    IntPtr.Zero,
                    Environment.CurrentDirectory,
                    ref si,
                    out pi);

                if (!created)
                    ThrowLastWin32("CreateProcess");

                _pi = pi;

                // 属性リストは CreateProcess が戻った後に解放できる。
                NativeMethods.DeleteProcThreadAttributeList(_attrList);
                Marshal.FreeHGlobal(_attrList);
                _attrList = IntPtr.Zero;
                attrInitialized = false;

                _readThread = new Thread(ReadLoop);
                _readThread.IsBackground = true;
                _readThread.Name = "ConPTY output reader";
                _readThread.Start();
            }
            catch
            {
                if (attrInitialized && _attrList != IntPtr.Zero)
                {
                    NativeMethods.DeleteProcThreadAttributeList(_attrList);
                    Marshal.FreeHGlobal(_attrList);
                    _attrList = IntPtr.Zero;
                }
                else if (_attrList != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(_attrList);
                    _attrList = IntPtr.Zero;
                }

                CloseRawHandle(ref inputRead);
                CloseRawHandle(ref inputWrite);
                CloseRawHandle(ref outputRead);
                CloseRawHandle(ref outputWrite);

                CleanupAfterStartFailure();
                throw;
            }
            finally
            {
                CloseRawHandle(ref inputRead);
                CloseRawHandle(ref inputWrite);
                CloseRawHandle(ref outputRead);
                CloseRawHandle(ref outputWrite);
            }
        }

        public void Resize(short cols, short rows)
        {
            lock (_disposeLock)
            {
                if (_disposed || _hPC == IntPtr.Zero)
                    return;

                int hr = NativeMethods.ResizePseudoConsole(
                    _hPC, new NativeMethods.COORD(cols, rows));

                if (hr != NativeMethods.S_OK)
                    throw new InvalidOperationException(
                        "ResizePseudoConsole failed: HRESULT=0x" + hr.ToString("X8"));
            }
        }

        public void WriteInput(byte[] data, int offset, int count)
        {
            if (data == null)
                throw new ArgumentNullException("data");
            if (offset < 0 || count < 0 || offset + count > data.Length)
                throw new ArgumentOutOfRangeException();
            if (count == 0)
                return;

            lock (_writeLock)
            {
                lock (_disposeLock)
                {
                    if (_stopping || _disposed || _inputStream == null)
                        return;

                    try
                    {
                        _inputStream.Write(data, offset, count);
                        _inputStream.Flush();
                    }
                    catch (ObjectDisposedException) { }
                    catch (IOException) { }
                }
            }
        }

        private void ReadLoop()
        {
            byte[] buffer = new byte[4096];

            try
            {
                while (!_stopping)
                {
                    int count = _outputStream.Read(buffer, 0, buffer.Length);
                    if (count <= 0)
                        break;

                    byte[] copy = new byte[count];
                    Buffer.BlockCopy(buffer, 0, copy, 0, count);

                    Action<byte[], int> handler = OutputReceived;
                    if (handler != null)
                        handler(copy, count);
                }
            }
            catch (ObjectDisposedException) { }
            catch (IOException) { }
            finally
            {
                if (_pi.hProcess != IntPtr.Zero)
                {
                    uint wait = NativeMethods.WaitForSingleObject(_pi.hProcess, 0);
                    if (wait == 0)
                    {
                        Action<int> exited = ProcessExited;
                        if (exited != null)
                            exited(_pi.dwProcessId);
                    }
                }
            }
        }

        private void CleanupAfterStartFailure()
        {
            lock (_disposeLock)
            {
                if (_hPC != IntPtr.Zero)
                {
                    NativeMethods.ClosePseudoConsole(_hPC);
                    _hPC = IntPtr.Zero;
                }

                // CreateProcess 成功後に別の初期化処理が失敗した場合、
                // 子プロセスを残さない。
                if (_pi.hProcess != IntPtr.Zero)
                {
                    NativeMethods.TerminateProcess(_pi.hProcess, 1);
                    NativeMethods.WaitForSingleObject(_pi.hProcess, 2000);
                }

                if (_inputStream != null) { _inputStream.Dispose(); _inputStream = null; }
                if (_outputStream != null) { _outputStream.Dispose(); _outputStream = null; }

                if (_inputWriteHandle != null) { _inputWriteHandle.Dispose(); _inputWriteHandle = null; }
                if (_outputReadHandle != null) { _outputReadHandle.Dispose(); _outputReadHandle = null; }

                CloseProcessHandles();
            }
        }

        private void CloseProcessHandles()
        {
            if (_pi.hThread != IntPtr.Zero)
            {
                NativeMethods.CloseHandle(_pi.hThread);
                _pi.hThread = IntPtr.Zero;
            }

            if (_pi.hProcess != IntPtr.Zero)
            {
                NativeMethods.CloseHandle(_pi.hProcess);
                _pi.hProcess = IntPtr.Zero;
            }
        }

        private static void CloseRawHandle(ref IntPtr handle)
        {
            if (handle != IntPtr.Zero && handle != new IntPtr(-1))
            {
                NativeMethods.CloseHandle(handle);
                handle = IntPtr.Zero;
            }
        }

        private static void ThrowLastWin32(string operation)
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(), operation + " failed");
        }

        public void Dispose()
        {
            lock (_disposeLock)
            {
                if (_disposed)
                    return;

                _disposed = true;
                _stopping = true;

                // ConPTYを閉じ、パイプの読み込み終了を促す。
                if (_hPC != IntPtr.Zero)
                {
                    NativeMethods.ClosePseudoConsole(_hPC);
                    _hPC = IntPtr.Zero;
                }

                if (_inputStream != null)
                {
                    try { _inputStream.Dispose(); } catch { }
                    _inputStream = null;
                    _inputWriteHandle = null;
                }
                else if (_inputWriteHandle != null)
                {
                    _inputWriteHandle.Dispose();
                    _inputWriteHandle = null;
                }

                if (_outputStream != null)
                {
                    try { _outputStream.Dispose(); } catch { }
                    _outputStream = null;
                    _outputReadHandle = null;
                }
                else if (_outputReadHandle != null)
                {
                    _outputReadHandle.Dispose();
                    _outputReadHandle = null;
                }
            }

            // 読み込みスレッドが終了する時間を与える。
            if (_readThread != null && _readThread.IsAlive &&
                Thread.CurrentThread != _readThread)
                _readThread.Join(1500);

            lock (_disposeLock)
            {
                if (_pi.hProcess != IntPtr.Zero)
                {
                    uint wait = NativeMethods.WaitForSingleObject(
                        _pi.hProcess, 2000);

                    // CMDが残っている場合は終了させる。
                    if (wait == 0x00000102) // WAIT_TIMEOUT
                    {
                        NativeMethods.TerminateProcess(_pi.hProcess, 1);
                        NativeMethods.WaitForSingleObject(_pi.hProcess, 2000);
                    }
                }

                CloseProcessHandles();

                if (_attrList != IntPtr.Zero)
                {
                    NativeMethods.DeleteProcThreadAttributeList(_attrList);
                    Marshal.FreeHGlobal(_attrList);
                    _attrList = IntPtr.Zero;
                }
            }
        }
    }
}
