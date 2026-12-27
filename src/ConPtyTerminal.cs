using System;
using System.ComponentModel;
using System.Text;
using System.Windows.Forms;

namespace ConPty
{
    /// <summary>ConPTY端末を表示するWinFormsコントロール。</summary>
    [DefaultEvent("OutputReceived")]
    [DefaultProperty("FontName")]
    public sealed class ConPtyTerminal : UserControl
    {
        private readonly TerminalPanel _panel;
        private ConPtySession _session;
        private Decoder _decoder;
        private bool _starting;
        private bool _running;
        private bool _disposed;
        private string _fontName = "MS Gothic";

        public event EventHandler ProcessStarted;
        public event EventHandler<ProcessExitedEventArgs> ProcessExited;
        public event EventHandler<TerminalOutputEventArgs> OutputReceived;
        public event EventHandler<TerminalErrorEventArgs> ErrorOccurred;

        public ConPtyTerminal()
        {
            _panel = new TerminalPanel();
            _panel.Dock = DockStyle.Fill;
            _panel.InputEncoded += Panel_InputEncoded;
            _panel.GridSizeChanged += Panel_GridSizeChanged;
            Controls.Add(_panel);
            BackColor = System.Drawing.Color.Black;
        }

        [Category("Appearance")]
        [DefaultValue("MS Gothic")]
        public string FontName
        {
            get { return _fontName; }
            set
            {
                if (string.IsNullOrEmpty(value))
                    throw new ArgumentException("FontName must not be empty.");
                _fontName = value;
                System.Drawing.Font oldFont = _panel.Font;
                _panel.Font = new System.Drawing.Font(value, 11f, System.Drawing.FontStyle.Regular);
                if (oldFont != null) oldFont.Dispose();
            }
        }

        [Browsable(false)]
        public bool IsRunning { get { return _running; } }

        [Browsable(false)]
        public int ProcessId
        {
            get { return _session == null ? 0 : _session.ProcessId; }
        }

        public void StartCommandPrompt()
        {
            string comspec = Environment.GetEnvironmentVariable("ComSpec");
            if (string.IsNullOrEmpty(comspec))
                comspec = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
            Start("\"" + comspec + "\" /Q");
        }

        public void StartPowerShell()
        {
            Start("PowerShell.exe");
        }

        public void Start(string commandLine)
        {
            if (_disposed) throw new ObjectDisposedException("ConPtyTerminal");
            if (_running || _starting) throw new InvalidOperationException("Terminal is already running.");
            if (string.IsNullOrWhiteSpace(commandLine)) throw new ArgumentException("commandLine is empty.");

            _starting = true;
            try
            {
                if (_session != null)
                {
                    DetachSessionEvents(_session);
                    _session.Dispose();
                    _session = null;
                }

                int cols = Math.Max(20, _panel.GetColumnCount());
                int rows = Math.Max(5, _panel.ClientSize.Height / Math.Max(1, _panel.Font.Height));
                _panel.SetGrid(cols, rows);
                _decoder = Encoding.UTF8.GetDecoder();

                _session = new ConPtySession();
                _session.OutputReceived += Session_OutputReceived;
                _session.ProcessExited += Session_ProcessExited;
                _session.Start(commandLine, (short)cols, (short)rows);
                _running = true;

                EventHandler handler = ProcessStarted;
                if (handler != null) handler(this, EventArgs.Empty);
                _panel.Focus();
            }
            catch (Exception ex)
            {
                _running = false;
                if (_session != null)
                {
                    DetachSessionEvents(_session);
                    _session.Dispose();
                    _session = null;
                }
                RaiseError(ex);
                throw;
            }
            finally
            {
                _starting = false;
            }
        }

        public void Write(string text)
        {
            if (text == null) throw new ArgumentNullException("text");
            if (!_running || _session == null) throw new InvalidOperationException("Terminal is not running.");
            byte[] data = Encoding.UTF8.GetBytes(text);
            _session.WriteInput(data, 0, data.Length);
        }

        public void Stop()
        {
            ConPtySession old = _session;
            _session = null;
            _running = false;
            if (old != null)
            {
                DetachSessionEvents(old);
                old.Dispose();
            }
        }

        private void Panel_InputEncoded(byte[] data)
        {
            if (_running && _session != null)
                _session.WriteInput(data, 0, data.Length);
        }

        private void Panel_GridSizeChanged(int cols, int rows)
        {
            if (!_running || _session == null) return;
            try { _session.Resize((short)cols, (short)rows); }
            catch (Exception ex) { RaiseError(ex); }
        }

        private void Session_OutputReceived(byte[] buffer, int count)
        {
            try
            {
                char[] chars = new char[_decoder.GetCharCount(buffer, 0, count, false)];
                int charCount = _decoder.GetChars(buffer, 0, count, chars, 0, false);
                string output = new string(chars, 0, charCount);
                if (IsDisposed || !IsHandleCreated) return;
                BeginInvoke((Action)delegate
                {
                    if (IsDisposed) return;
                    _panel.Feed(output);
                    EventHandler<TerminalOutputEventArgs> handler = OutputReceived;
                    if (handler != null) handler(this, new TerminalOutputEventArgs(output));
                });
            }
            catch (InvalidOperationException) { }
            catch (Exception ex) { RaiseError(ex); }
        }

        private void Session_ProcessExited(int processId)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke((Action)delegate
                {
                    _running = false;
                    EventHandler<ProcessExitedEventArgs> handler = ProcessExited;
                    if (handler != null) handler(this, new ProcessExitedEventArgs(processId));
                });
            }
            catch (InvalidOperationException) { }
        }

        private void RaiseError(Exception exception)
        {
            if (IsDisposed) return;
            EventHandler<TerminalErrorEventArgs> handler = ErrorOccurred;
            if (handler == null) return;
            if (InvokeRequired && IsHandleCreated)
            {
                try { BeginInvoke((Action)delegate { handler(this, new TerminalErrorEventArgs(exception)); }); }
                catch (InvalidOperationException) { }
            }
            else handler(this, new TerminalErrorEventArgs(exception));
        }

        private void DetachSessionEvents(ConPtySession session)
        {
            session.OutputReceived -= Session_OutputReceived;
            session.ProcessExited -= Session_ProcessExited;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_disposed)
            {
                _disposed = true;
                _panel.InputEncoded -= Panel_InputEncoded;
                _panel.GridSizeChanged -= Panel_GridSizeChanged;
                Stop();
            }
            base.Dispose(disposing);
        }
    }

    public sealed class ProcessExitedEventArgs : EventArgs
    {
        public int ProcessId { get; private set; }
        public ProcessExitedEventArgs(int processId) { ProcessId = processId; }
    }

    public sealed class TerminalOutputEventArgs : EventArgs
    {
        public string Text { get; private set; }
        public TerminalOutputEventArgs(string text) { Text = text; }
    }

    public sealed class TerminalErrorEventArgs : EventArgs
    {
        public Exception Exception { get; private set; }
        public TerminalErrorEventArgs(Exception exception) { Exception = exception; }
    }
}
