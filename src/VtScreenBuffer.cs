using System;

namespace ConPty
{
    internal struct VtCell
    {
        public char Ch;
        public int Fg;
        public int Bg;
        public bool Bold;
        public bool Inverse;
        // 全角文字の2列目を示す。文字そのものは左側セルに保持する。
        public bool IsWideContinuation;
    }

    // CMDの基本的な画面制御に対応する簡易VTスクリーンバッファ。
    // xterm.js相当の完全なVT実装ではない。
    internal sealed class VtScreenBuffer
    {
        private enum ParseState { Ground, Escape, Csi, Osc, OscEsc, SkipString, SkipStringEsc }

        private ParseState _state = ParseState.Ground;
        private readonly System.Text.StringBuilder _params =
            new System.Text.StringBuilder();

        private int _fg = -1;
        private int _bg = -1;
        private bool _bold;
        private bool _inverse;
        private bool _wrapPending;

        public int Cols { get; private set; }
        public int Rows { get; private set; }
        public VtCell[,] Cells { get; private set; }
        public int CursorRow { get; private set; }
        public int CursorCol { get; private set; }
        public bool CursorVisible { get; private set; }

        public VtScreenBuffer(int cols, int rows)
        {
            CursorVisible = true;
            Resize(cols, rows);
        }

        public void Resize(int cols, int rows)
        {
            cols = Math.Max(10, cols);
            rows = Math.Max(3, rows);

            VtCell[,] next = new VtCell[rows, cols];
            VtCell blank = Blank();

            for (int r = 0; r < rows; r++)
                for (int c = 0; c < cols; c++)
                    next[r, c] = blank;

            if (Cells != null)
            {
                for (int r = 0; r < Math.Min(Rows, rows); r++)
                    for (int c = 0; c < Math.Min(Cols, cols); c++)
                        next[r, c] = Cells[r, c];
            }

            Cells = next;
            Cols = cols;
            Rows = rows;
            CursorRow = Math.Min(CursorRow, rows - 1);
            CursorCol = Math.Min(CursorCol, cols - 1);
            _wrapPending = false;
        }

        private static VtCell Blank()
        {
            return new VtCell { Ch = ' ', Fg = -1, Bg = -1 };
        }

        public void Clear()
        {
            ClearCells();
            CursorRow = 0;
            CursorCol = 0;
            _wrapPending = false;
        }

        private void ClearCells()
        {
            VtCell blank = Blank();
            for (int r = 0; r < Rows; r++)
                for (int c = 0; c < Cols; c++)
                    Cells[r, c] = blank;
        }

        public void Feed(string text)
        {
            if (string.IsNullOrEmpty(text))
                return;

            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];

                switch (_state)
                {
                    case ParseState.Ground:
                        Ground(ch);
                        break;

                    case ParseState.Escape:
                        Escape(ch);
                        break;

                    case ParseState.Csi:
                        Csi(ch);
                        break;

                    case ParseState.Osc:
                        if (ch == '\x07') _state = ParseState.Ground;
                        else if (ch == '\x1b') _state = ParseState.OscEsc;
                        break;

                    case ParseState.OscEsc:
                        if (ch == '\\') _state = ParseState.Ground;
                        else if (ch != '\x1b') _state = ParseState.Osc;
                        break;

                    case ParseState.SkipString:
                        if (ch == '\x1b') _state = ParseState.SkipStringEsc;
                        break;

                    case ParseState.SkipStringEsc:
                        if (ch == '\\') _state = ParseState.Ground;
                        else if (ch != '\x1b') _state = ParseState.SkipString;
                        break;
                }
            }
        }

        private void Ground(char ch)
        {
            if (ch == '\x1b') { _state = ParseState.Escape; return; }
            if (ch == '\r') { CursorCol = 0; _wrapPending = false; return; }
            if (ch == '\n') { LineFeed(); _wrapPending = false; return; }
            if (ch == '\b')
            {
                if (_wrapPending)
                {
                    CursorCol = Cols - 1;
                    _wrapPending = false;
                }
                else
                    CursorCol = Math.Max(0, CursorCol - 1);
                NormalizeCursorToWideLead();
                return;
            }
            if (ch == '\t')
            {
                CursorCol = Math.Min(Cols - 1, ((CursorCol / 8) + 1) * 8);
                NormalizeCursorToWideLead();
                _wrapPending = false;
                return;
            }
            if (ch < ' ' || ch == '\x7f')
                return;

            int width = GetCharacterWidth(ch);
            if (width == 0)
                return;

            if (_wrapPending || (width == 2 && CursorCol >= Cols - 1))
            {
                CursorCol = 0;
                LineFeed();
                _wrapPending = false;
            }

            ClearWideCharacterAt(CursorRow, CursorCol);
            if (width == 2)
                ClearWideCharacterAt(CursorRow, CursorCol + 1);

            Cells[CursorRow, CursorCol] = new VtCell
            {
                Ch = ch, Fg = _fg, Bg = _bg,
                Bold = _bold, Inverse = _inverse,
                IsWideContinuation = false
            };

            if (width == 2)
            {
                Cells[CursorRow, CursorCol + 1] = new VtCell
                {
                    Ch = ' ', Fg = _fg, Bg = _bg,
                    Bold = _bold, Inverse = _inverse,
                    IsWideContinuation = true
                };
            }

            int nextCol = CursorCol + width;
            if (nextCol >= Cols)
            {
                CursorCol = Cols - 1;
                _wrapPending = true;
            }
            else
                CursorCol = nextCol;
        }

        // 東アジア幅の簡易判定。ASCII・半角カナは1セル、CJK全角は2セル。
        private static int GetCharacterWidth(char ch)
        {
            int c = (int)ch;
            if (c < 0x20 || (c >= 0x7f && c < 0xa0))
                return 0;

            // 結合文字は幅0（結合して描画する処理自体は未実装）。
            if ((c >= 0x0300 && c <= 0x036f) ||
                (c >= 0x1ab0 && c <= 0x1aff) ||
                (c >= 0x1dc0 && c <= 0x1dff) ||
                (c >= 0x20d0 && c <= 0x20ff) ||
                (c >= 0xfe20 && c <= 0xfe2f))
                return 0;

            if (c >= 0x1100 &&
                (c <= 0x115f || c == 0x2329 || c == 0x232a ||
                 (c >= 0x2e80 && c <= 0xa4cf && c != 0x303f) ||
                 (c >= 0xac00 && c <= 0xd7a3) ||
                 (c >= 0xf900 && c <= 0xfaff) ||
                 (c >= 0xfe10 && c <= 0xfe19) ||
                 (c >= 0xfe30 && c <= 0xfe6f) ||
                 (c >= 0xff01 && c <= 0xff60) ||
                 (c >= 0xffe0 && c <= 0xffe6) ||
                 (c >= 0x20000 && c <= 0x3fffd)))
                return 2;

            return 1;
        }

        private void ClearWideCharacterAt(int row, int col)
        {
            if (row < 0 || row >= Rows || col < 0 || col >= Cols)
                return;

            VtCell blank = Blank();
            if (Cells[row, col].IsWideContinuation)
            {
                Cells[row, col] = blank;
                if (col > 0)
                    Cells[row, col - 1] = blank;
            }
            else
            {
                Cells[row, col] = blank;
                if (col + 1 < Cols && Cells[row, col + 1].IsWideContinuation)
                    Cells[row, col + 1] = blank;
            }
        }

        private void NormalizeCursorToWideLead()
        {
            if (CursorCol > 0 && CursorCol < Cols &&
                Cells[CursorRow, CursorCol].IsWideContinuation)
                CursorCol--;
        }

        private void Escape(char ch)
        {
            if (ch == '[')
            {
                _params.Length = 0;
                _state = ParseState.Csi;
            }
            else if (ch == ']')
                _state = ParseState.Osc;
            else if (ch == 'P' || ch == 'X' || ch == '^' || ch == '_')
                _state = ParseState.SkipString;
            else
            {
                if (ch == 'c')
                {
                    ResetAttributes();
                    Clear();
                    CursorVisible = true;
                }
                _state = ParseState.Ground;
            }
        }

        private void Csi(char ch)
        {
            if ((ch >= '0' && ch <= '9') || ch == ';' || ch == '?')
            {
                _params.Append(ch);
                return;
            }

            if (ch >= 0x40 && ch <= 0x7e)
            {
                ExecuteCsi(ch);
                _state = ParseState.Ground;
                return;
            }

            if (ch < 0x20)
                return;

            _state = ParseState.Ground;
        }

        private int[] GetParams()
        {
            string s = _params.ToString().TrimStart('?');
            if (s.Length == 0) return new int[] { 0 };

            string[] parts = s.Split(';');
            int[] values = new int[parts.Length];

            for (int i = 0; i < parts.Length; i++)
            {
                int n;
                values[i] = int.TryParse(parts[i], out n) ? n : 0;
            }
            return values;
        }

        private void ExecuteCsi(char finalChar)
        {
            int[] p = GetParams();
            int a = p.Length > 0 ? p[0] : 0;
            int b = p.Length > 1 ? p[1] : 0;
            bool privateMode = _params.Length > 0 && _params[0] == '?';

            if (privateMode && (finalChar == 'h' || finalChar == 'l'))
            {
                for (int i = 0; i < p.Length; i++)
                    if (p[i] == 25) CursorVisible = finalChar == 'h';
                return;
            }

            _wrapPending = false;

            switch (finalChar)
            {
                case 'A': CursorRow = Math.Max(0, CursorRow - Math.Max(1, a)); break;
                case 'B': CursorRow = Math.Min(Rows - 1, CursorRow + Math.Max(1, a)); break;
                case 'C': CursorCol = Math.Min(Cols - 1, CursorCol + Math.Max(1, a)); NormalizeCursorToWideLead(); break;
                case 'D': CursorCol = Math.Max(0, CursorCol - Math.Max(1, a)); NormalizeCursorToWideLead(); break;
                case 'E': CursorRow = Math.Min(Rows - 1, CursorRow + Math.Max(1, a)); CursorCol = 0; break;
                case 'F': CursorRow = Math.Max(0, CursorRow - Math.Max(1, a)); CursorCol = 0; break;
                case 'G': CursorCol = Clamp((a == 0 ? 1 : a) - 1, 0, Cols - 1); NormalizeCursorToWideLead(); break;
                case 'd': CursorRow = Clamp((a == 0 ? 1 : a) - 1, 0, Rows - 1); break;
                case 'H':
                case 'f':
                    CursorRow = Clamp((a == 0 ? 1 : a) - 1, 0, Rows - 1);
                    CursorCol = Clamp((b == 0 ? 1 : b) - 1, 0, Cols - 1);
                    NormalizeCursorToWideLead();
                    break;
                case 'J': EraseDisplay(a); break;
                case 'K': EraseLine(a); break;
                case 'm': Sgr(p); break;
            }

            NormalizeCursorToWideLead();
        }

        private static int Clamp(int value, int min, int max)
        {
            return Math.Max(min, Math.Min(max, value));
        }

        private void LineFeed()
        {
            if (CursorRow < Rows - 1)
            {
                CursorRow++;
                return;
            }

            for (int r = 1; r < Rows; r++)
                for (int c = 0; c < Cols; c++)
                    Cells[r - 1, c] = Cells[r, c];

            VtCell blank = Blank();
            for (int c = 0; c < Cols; c++)
                Cells[Rows - 1, c] = blank;
        }

        private void EraseDisplay(int mode)
        {
            VtCell blank = Blank();

            if (mode == 2 || mode == 3)
            {
                // CSI 2J / 3J は画面を消去するがカーソル位置は維持する。
                ClearCells();
                return;
            }

            if (mode == 0)
            {
                EraseLine(0);
                for (int r = CursorRow + 1; r < Rows; r++)
                    for (int c = 0; c < Cols; c++) Cells[r, c] = blank;
            }
            else if (mode == 1)
            {
                EraseLine(1);
                for (int r = 0; r < CursorRow; r++)
                    for (int c = 0; c < Cols; c++) Cells[r, c] = blank;
            }
        }

        private void EraseLine(int mode)
        {
            VtCell blank = Blank();
            int first = mode == 1 ? 0 : CursorCol;
            int last = mode == 0 ? Cols - 1 : CursorCol;

            bool startsOnContinuation = first < Cols &&
                Cells[CursorRow, first].IsWideContinuation;

            for (int c = first; c <= last && c < Cols; c++)
                Cells[CursorRow, c] = blank;

            // 消去範囲の境界で全角文字が半分だけ残らないようにする。
            if (startsOnContinuation && first > 0)
                Cells[CursorRow, first - 1] = blank;
            if (last + 1 < Cols && Cells[CursorRow, last + 1].IsWideContinuation)
                Cells[CursorRow, last + 1] = blank;
        }

        private void Sgr(int[] p)
        {
            for (int i = 0; i < p.Length; i++)
            {
                int n = p[i];
                if (n == 0) ResetAttributes();
                else if (n == 1) _bold = true;
                else if (n == 22) _bold = false;
                else if (n == 7) _inverse = true;
                else if (n == 27) _inverse = false;
                else if (n == 39) _fg = -1;
                else if (n == 49) _bg = -1;
                else if (n >= 30 && n <= 37) _fg = n - 30;
                else if (n >= 40 && n <= 47) _bg = n - 40;
                else if (n >= 90 && n <= 97) _fg = n - 90 + 8;
                else if (n >= 100 && n <= 107) _bg = n - 100 + 8;
            }
        }

        private void ResetAttributes()
        {
            _fg = -1;
            _bg = -1;
            _bold = false;
            _inverse = false;
        }
    }
}
