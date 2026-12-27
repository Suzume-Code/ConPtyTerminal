# ConPtyTerminal.dll

## 概要 / Overview
ConPTYを利用するWinForms用端末コントロールです。<br>
公開するコントロールは `ConPtyTerminal` のみです。<br>
内部実装 (`TerminalPanel` / `ConPtySession` / `VtScreenBuffer` / `NativeMethods`) は `internal` です。

## ビルド環境 / Build Environment
- C# 5
- .NET Framework 4.8.1
- Windows 10 version 1809以降 / Windows 11
- WinForms

MS-DOS で `コンパイル.bat` を実行し、ビルドしてください。<br>
素のウィンドウズで実行できる環境であれば問題ありません。

## ホストアプリでの利用 / Use in the Host Application

1. ホスト側をWindows Formsアプリケーション (.NET Framework 4.8.1) にします。
2. `ConPtyTerminal.dll` への参照を追加します。
3. フォームに `ConPty.ConPtyTerminal` を配置します（コードから生成しても構いません）。

```csharp
using System;
using System.Windows.Forms;
using ConPty;

public partial class MainForm : Form
{
    private ConPtyTerminal terminal;

    public MainForm()
    {
        InitializeComponent();

        terminal = new ConPtyTerminal();
        terminal.Dock = DockStyle.Fill;
        Controls.Add(terminal);

        terminal.ProcessExited += terminal_ProcessExited;
        terminal.ErrorOccurred += terminal_ErrorOccurred;
        Shown += MainForm_Shown;
    }

    private void MainForm_Shown(object sender, EventArgs e)
    {
        terminal.StartCommandPrompt();
        // 任意のプログラムを起動する場合:
        // terminal.Start("\"C:\\Path\\app.exe\" --option");
    }

    private void terminal_ProcessExited(object sender, ProcessExitedEventArgs e)
    {
        Text = "CMD終了 PID=" + e.ProcessId;
    }

    private void terminal_ErrorOccurred(object sender, TerminalErrorEventArgs e)
    {
        MessageBox.Show(this, e.Exception.Message);
    }

    private void SendCommand()
    {
        terminal.Write("dir\r\n");
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        terminal.Stop();
        base.OnFormClosed(e);
    }
}
```

### 実装画面 / Implementation Screen
<img src="./fig/sample2.png">

```csharp
terminal = new ConPtyTerminal();
terminal.Location = new Point(10, 460);
terminal.Size = new Size(780, 400);
terminal.TabStop = false;
terminal.BackColor = Color.Black;
terminal.ForeColor = Color.LimeGreen;
terminal.Font = new Font("MS Gothic", 11f, FontStyle.Regular);
```

## 公開API / Public API

- `Start(string commandLine)` : 指定したコマンドラインで起動
- `StartCommandPrompt()` : cmd.exeを起動
- `StartPowerShell()` : PowerShellを起動
- `Write(string text)` : UTF-8で入力を送信
- `Stop()` : セッションを終了
- `IsRunning` : 起動状態
- `ProcessId` : プロセスID
- `ProcessStarted` / `ProcessExited` / `OutputReceived` / `ErrorOccurred`

## 注意
- ConPTYはWindows 10 version 1809以降が必要です。
- このVTスクリーンバッファはCMDの基本表示を目的とした簡易実装です。<br>Windows Terminal等と同等の完全なVT実装ではありません。
- `Start` は同一コントロールのセッションが動作中の間は再呼び出しできません。<br>終了後は古いセッションを解放してから再起動できます。
- `Start` の `commandLine` はWindowsのCreateProcessに渡すコマンドライン文字列です。<br>実行ファイルのパスに空白が含まれる場合は引用符で囲んでください。
- 実機ビルド・実行試験はこの生成環境では行っていますが、<br>まずホスト側でCMD起動、文字入力、`dir`、`cls`、終了を確認してください。
- カラー属性のハンドリングが上手くできていません。

## ライセンス / License

The MIT License (MIT)

Copyright 2026 Suzume-Code

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
