# 範囲PDF (RangePDF)

ドラッグで選んだ画面の範囲を、ボタンを押すたびに PDF の 1 ページとして保存する Windows 用ソフトです。

選んだ範囲は青い枠として画面に残り、枠の中はそのまま操作やスクロールができます。資料やウェブページを少しずつ送りながら、同じ PDF にページを足していけます。

> 作りはじめたばかりの最初の版です。不具合が残っている可能性があります。

## できること

- ショートカットキー（最初は Ctrl + Shift + P）で範囲選択を開始
- 選んだ範囲は「消す」を押すまで画面に残る（枠の中は下のアプリをそのまま操作できる）
- 枠の右上の「PDFにする」で、押した瞬間の枠の中を PDF の 1 ページとして追加
- 枠 1 つにつき PDF 1 ファイル。押すたびにページが増え、「消す」で完成
- 保存先フォルダは最初に一度だけ選ぶ（あとから変更可）
- 画像は劣化なしで保存（文字の検索やコピーはできません）

## 動作環境

- Windows 11
- 追加のインストールは不要（Windows に標準で入っている .NET Framework 4.8 で動きます）

## 使い方

1. `RangePDF.exe` を起動する（はじめての起動のときだけ、PDF の保存先フォルダを聞かれます）
2. ショートカットキーを押し、暗くなった画面で PDF にしたい範囲をドラッグで囲む（やめるときは Esc）
3. 青い枠が残るので、右上の「PDFにする」を押す（保存できると枠が一瞬緑になります）
4. 「消す」を押すと枠が消えて、その PDF は完成

終了するときは、画面右下（「＾」の中にあることもあります）の青いアイコンを右クリックして「終了」を選びます。

PDF のファイル名は、最初に「PDFにする」を押した日時になります（例：`2026-12-23_0152.pdf`）。

## ショートカットキーの変え方

1. ソフトを終了する
2. `%APPDATA%\RangePDF\settings.ini` をメモ帳で開く
3. `Hotkey=Ctrl+Shift+P` の行を書きかえて保存する（例：`Hotkey=Ctrl+Alt+P`）
4. ソフトを起動し直す

Ctrl・Shift・Alt・Win のうち 1 つ以上と、キー 1 つを `+` でつなぎます。左右の Ctrl は区別されません。

## ビルド方法

ソースは `RangePDF.cs` の 1 ファイルだけです。C# 5 の書き方に限定しているので、Windows に標準で入っているコンパイラでビルドできるようにしてあります。

Windows の場合（`build.bat` をダブルクリック。※この手順は未検証です）:

```
%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe /nologo /target:winexe /optimize+ /codepage:65001 /win32icon:RangePDF.ico /r:System.Windows.Forms.dll /r:System.Drawing.dll /out:RangePDF.exe RangePDF.cs
```

Mono の場合（これまでの版はこの方法でビルドしています）:

```
mcs -langversion:5 -target:winexe -optimize+ -platform:anycpu -win32icon:RangePDF.ico -r:System.Windows.Forms.dll -r:System.Drawing.dll -out:RangePDF.exe RangePDF.cs
```

Mono でビルドするときは、Mono にしかない機能（例：`string.Split(char)`）を使うと Windows で起動時にエラーになるので注意してください。

## ライセンス

MIT License（`LICENSE` を参照）
