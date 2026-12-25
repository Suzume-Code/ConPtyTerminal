using System;
using System.Drawing;
using System.Text;
using System.Windows.Forms;

namespace ConPty
{
    internal sealed class TerminalPanel : Control
    {
        private readonly VtScreenBuffer _screen = new VtScreenBuffer(100, 30);
        private readonly object _screenLock = new object();

        public event Action<byte[]> InputEncoded;
        public event Action<int, int> GridSizeChanged;

        private readonly Color[] _ansi =
        {
            Color.FromArgb(0,0,0), Color.FromArgb(205,49,49),
            Color.FromArgb(13,188,121), Color.FromArgb(229,229,16),
            Color.FromArgb(36,114,200), Color.FromArgb(188,63,188),
            Color.FromArgb(17,168,205), Color.FromArgb(229,229,229),
            Color.FromArgb(102,102,102), Color.FromArgb(241,76,76),
            Color.FromArgb(35,209,139), Color.FromArgb(245,245,67),
            Color.FromArgb(59,142,234), Color.FromArgb(214,112,214),
            Color.FromArgb(41,184,219), Color.FromArgb(255,255,255)
        };

        public TerminalPanel()
        {
            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw, true);

            TabStop = true;
            BackColor = Color.Black;
            ForeColor = Color.LimeGreen;
            Font = new Font("MS Gothic", 11f, FontStyle.Regular);
        }

        public void Feed(string text)
        {
            lock (_screenLock)
                _screen.Feed(text);

            if (!IsDisposed)
                Invalidate();
        }

        public void SetGrid(int cols, int rows)
        {
            lock (_screenLock)
                _screen.Resize(cols, rows);

            Invalidate();
        }

        protected override bool IsInputKey(Keys keyData)
        {
            Keys key = keyData & Keys.KeyCode;
            if (key == Keys.Tab || key == Keys.Enter ||
                key == Keys.Escape || key == Keys.Up ||
                key == Keys.Down || key == Keys.Left ||
                key == Keys.Right || key == Keys.Home ||
                key == Keys.End || key == Keys.Delete ||
                key == Keys.Insert || key == Keys.PageUp ||
                key == Keys.PageDown)
                return true;

            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            byte[] data = null;

            if (e.Control && e.KeyCode == Keys.C)
                data = new byte[] { 0x03 };
            else if (e.KeyCode == Keys.Enter)
                data = new byte[] { 0x0d };
            else if (e.KeyCode == Keys.Back)
                data = new byte[] { 0x08 };
            else if (e.KeyCode == Keys.Tab)
                data = new byte[] { 0x09 };
            else if (e.KeyCode == Keys.Escape)
                data = new byte[] { 0x1b };
            else if (e.KeyCode == Keys.Up)
                data = Encoding.UTF8.GetBytes("\x1b[A");
            else if (e.KeyCode == Keys.Down)
                data = Encoding.UTF8.GetBytes("\x1b[B");
            else if (e.KeyCode == Keys.Right)
                data = Encoding.UTF8.GetBytes("\x1b[C");
            else if (e.KeyCode == Keys.Left)
                data = Encoding.UTF8.GetBytes("\x1b[D");
            else if (e.KeyCode == Keys.Home)
                data = Encoding.UTF8.GetBytes("\x1b[H");
            else if (e.KeyCode == Keys.End)
                data = Encoding.UTF8.GetBytes("\x1b[F");
            else if (e.KeyCode == Keys.Delete)
                data = Encoding.UTF8.GetBytes("\x1b[3~");
            else if (e.KeyCode == Keys.PageUp)
                data = Encoding.UTF8.GetBytes("\x1b[5~");
            else if (e.KeyCode == Keys.PageDown)
                data = Encoding.UTF8.GetBytes("\x1b[6~");

            if (data != null)
            {
                Send(data);
                e.Handled = true;
                e.SuppressKeyPress = true;
            }

            base.OnKeyDown(e);
        }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            if (!char.IsControl(e.KeyChar))
            {
                Send(Encoding.UTF8.GetBytes(new char[] { e.KeyChar }));
                e.Handled = true;
            }

            base.OnKeyPress(e);
        }

        private void Send(byte[] data)
        {
            Action<byte[]> handler = InputEncoded;
            if (handler != null)
                handler(data);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);

            int cols = GetColumnCount();
            int rows = Math.Max(5, (int)(ClientSize.Height / Math.Max(1f, Font.Height)));

            Action<int, int> handler = GridSizeChanged;
            if (handler != null)
                handler(cols, rows);
        }

        private float MeasureCellWidth()
        {
            using (Graphics g = CreateGraphics())
            using (StringFormat format = (StringFormat)StringFormat.GenericTypographic.Clone())
            {
                format.FormatFlags |= StringFormatFlags.NoWrap;
                return g.MeasureString("M", Font, PointF.Empty, format).Width;
            }
        }

        public int GetColumnCount()
        {
            return Math.Max(20,
                (int)(ClientSize.Width / Math.Max(1f, MeasureCellWidth())));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.Clear(BackColor);

            lock (_screenLock)
            {
                float cw = MeasureCellWidth();
                float ch = Font.Height;

                using (StringFormat format = (StringFormat)StringFormat.GenericTypographic.Clone())
                {
                    format.FormatFlags |= StringFormatFlags.NoWrap;

                    for (int row = 0; row < _screen.Rows; row++)
                    {
                        for (int col = 0; col < _screen.Cols; col++)
                        {
                            VtCell cell = _screen.Cells[row, col];

                            Color fg = cell.Fg < 0 ? ForeColor : _ansi[cell.Fg & 15];
                            Color bg = cell.Bg < 0 ? BackColor : _ansi[cell.Bg & 15];

                            if (cell.Bold && cell.Fg >= 0 && cell.Fg < 8)
                                fg = _ansi[cell.Fg + 8];

                            if (cell.Inverse)
                            {
                                Color tmp = fg;
                                fg = bg;
                                bg = tmp;
                            }

                            float x = col * cw + 3;
                            float y = row * ch + 2;

                            if (bg != BackColor)
                            {
                                using (SolidBrush b = new SolidBrush(bg))
                                    e.Graphics.FillRectangle(b, x, y, cw + 1, ch);
                            }

                            if (!cell.IsWideContinuation && cell.Ch != ' ')
                            {
                                using (SolidBrush b = new SolidBrush(fg))
                                {
                                    float textWidth = IsWideCharacter(cell.Ch) ? cw * 2f : cw;
                                    e.Graphics.DrawString(
                                        cell.Ch.ToString(), Font, b,
                                        new RectangleF(x, y, textWidth + 1f, ch), format);
                                }
                            }
                        }
                    }

                    if (_screen.CursorVisible)
                    {
                        float x = _screen.CursorCol * cw + 3;
                        float y = _screen.CursorRow * ch + 2;
                        using (Pen p = new Pen(Color.Gainsboro))
                            e.Graphics.DrawRectangle(p, x, y, Math.Max(1, cw), ch - 1);
                    }
                }
            }
        }

        private static bool IsWideCharacter(char ch)
        {
            int c = (int)ch;
            return c >= 0x1100 &&
                (c <= 0x115f || c == 0x2329 || c == 0x232a ||
                 (c >= 0x2e80 && c <= 0xa4cf && c != 0x303f) ||
                 (c >= 0xac00 && c <= 0xd7a3) ||
                 (c >= 0xf900 && c <= 0xfaff) ||
                 (c >= 0xfe10 && c <= 0xfe19) ||
                 (c >= 0xfe30 && c <= 0xfe6f) ||
                 (c >= 0xff01 && c <= 0xff60) ||
                 (c >= 0xffe0 && c <= 0xffe6) ||
                 (c >= 0x20000 && c <= 0x3fffd));
        }
    }

    /*
    internal sealed class MainForm : Form
    {
        private readonly TerminalPanel _panel = new TerminalPanel();
        private readonly ConPtySession _session = new ConPtySession();
        private readonly Decoder _decoder = Encoding.UTF8.GetDecoder();
        private bool _started;

        public MainForm()
        {
            //Text = "ConPTY WinForms";
            //ClientSize = new Size(900, 540);
            //MinimumSize = new Size(500, 300);
            //BackColor = Color.FromArgb(30, 30, 30);

            //_panel.Dock = DockStyle.Fill;
            _panel.InputEncoded += delegate(byte[] data)
            {
                _session.WriteInput(data, 0, data.Length);
            };

            _panel.GridSizeChanged += delegate(int cols, int rows)
            {
                if (_started)
                {
                    try
                    {
                        _session.Resize((short)cols, (short)rows);
                    }
                    catch (Exception ex)
                    {
                        Text = "ConPTY WinForms - Resize error: " + ex.Message;
                    }
                }
            };

            //Controls.Add(_panel);

            _session.OutputReceived += Session_OutputReceived;

            Shown += MainForm_Shown;
        }

        private void MainForm_Shown(object sender, EventArgs e)
        {
            try
            {
                int cols = _panel.GetColumnCount();
                int rows = Math.Max(5, _panel.ClientSize.Height / _panel.Font.Height);

                _panel.SetGrid(cols, rows);

                string comspec = Environment.GetEnvironmentVariable("ComSpec");
                if (string.IsNullOrEmpty(comspec))
                    comspec = "C:\\Windows\\System32\\cmd.exe";

                _session.Start(
                    "\"" + comspec + "\" /Q",
                    (short)cols,
                    (short)rows);

                _started = true;
                _panel.Focus();
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    this,
                    ex.Message,
                    "ConPTY start error",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
        }

        private void Session_OutputReceived(byte[] buffer, int count)
        {
            char[] chars = new char[_decoder.GetCharCount(buffer, 0, count, false)];
            int charCount = _decoder.GetChars(
                buffer, 0, count, chars, 0, false);

            string text = new string(chars, 0, charCount);

            if (IsDisposed || !IsHandleCreated)
                return;

            try
            {
                BeginInvoke((Action)delegate
                {
                    if (!IsDisposed)
                        _panel.Feed(text);
                });
            }
            catch (InvalidOperationException) { }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _session.Dispose();
            base.OnFormClosed(e);
        }
    }
    */
}
