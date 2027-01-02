# AvaloniaRichEditor

[![NuGet](https://img.shields.io/nuget/v/AvaloniaRichEditor.svg)](https://www.nuget.org/packages/AvaloniaRichEditor)
[![Downloads](https://img.shields.io/nuget/dt/AvaloniaRichEditor.svg)](https://www.nuget.org/packages/AvaloniaRichEditor)
[![CI](https://github.com/centwon/AvaloniaRichEditor/actions/workflows/ci.yml/badge.svg)](https://github.com/centwon/AvaloniaRichEditor/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

**[Avalonia](https://avaloniaui.net)용 문서 편집 컨트롤**입니다. 문단과 목록, 중첩하거나 글줄 안에 흐르게 할 수 있는
표, 그림, 머리글·바닥글이 있는 쪽 보기, PDF 내보내기를 갖췄습니다. 문서는 HTML·RTF·JSON으로 저장하고 불러오며,
Word·한글(HWP)·브라우저에서 붙여 넣을 수 있습니다.

XAML 한 줄로 완성된 편집기(툴바·쪽 보기·확대·상태 표시줄)로 쓰거나, 내 화면 배치 안의 편집 상자로 쓸 수 있습니다.

*Read this in other languages: [English](README.md)*

<p align="center">
  <img src="docs/images/screenshot.png"
       alt="A4 쪽 위에 병합 머리행이 있는 표, 중첩 표, 문장 안에 흐르는 인라인 표가 보이는 화면"
       width="620">
</p>

<p align="center"><em>데모의 샘플 문서 — 병합하고 음영을 넣은 머리행, 중첩 표, 문장 안에 흐르는 인라인 표.
머리글·바닥글·쪽 번호가 있는 A4 쪽입니다.</em></p>

<p align="center">
  <img src="docs/images/demo.gif"
       alt="문장을 입력하고, 일부를 굵은 파랑으로 바꾸고, 표 열을 끌어 넓히고, 빈 셀에 입력해 행이 늘어나고, A4 쪽 보기로 바꾸는 장면"
       width="700">
</p>

<p align="center"><em>입력하고, 서식을 넣고, 표 열을 끌어 넓히고, 셀을 채워 행이 늘어나고, 종이로 바꿉니다.
모든 프레임은 컨트롤이 실제 입력을 받아 그린 것입니다.</em></p>

> 공개 API는 고정되었고 [SemVer](https://semver.org)를 따릅니다. 주 버전을 올리지 않고는 호환성을 깨지 않습니다.
> 동작이 바뀌는 변경은 [변경 기록](CHANGELOG.md)에 ⚠로 표시합니다.

## 나에게 맞을까? (Is it for you?)

앱에서 사용자가 **문서**를 쓰거나 고쳐야 한다면 **잘 맞습니다**:

- 앱 안에서 쓰는 메모·보고서·편지 — 제목, 목록, 표, 그림이 들어가는 글
- 인쇄하거나 PDF로 저장하는 문서 — 여백·머리글·쪽 번호가 있는 종이 위의 배치
- Word·한글·웹 페이지와 주고받는 내용 — 붙여 넣기, HTML·RTF로 내보내기
- 한글과 그 밖의 한중일 글자 — 입력 중인 조합 글자를 캐럿 자리에 그대로 보여 주는 IME

다음이 필요하다면 **맞지 않습니다**:

- **WPF의 `FlowDocument` API**: WPF `RichTextBox`의 생각에서 출발했지만 문서 모델과 API는 이 라이브러리
  고유의 것이라, WPF 코드를 그대로 옮길 수 없습니다
- **코드 편집기**: 구문 강조도 고정폭 격자도 없습니다. 그런 용도라면 AvaloniaEdit를 보세요
- **실시간 공동 편집**: 협업이나 변경 병합 계층이 없습니다
- **한 줄 입력칸이나 폼 필드**: Avalonia의 `TextBox`가 더 가볍습니다

## 요구 사항 (Requirements)

| | |
|---|---|
| 대상 프레임워크 | .NET 10 (`net10.0`) |
| Avalonia | **12.1.0 이상** (12.0.x는 빈 소프트 줄 배치에서 멈춥니다. 12.1.2로 테스트) |
| 의존성 | [Avalonia](https://github.com/AvaloniaUI/Avalonia)(Avalonia.Skia 패키지 포함), [HtmlAgilityPack](https://html-agility-pack.net/) — 이 둘뿐 |
| 플랫폼 | Windows에서 개발·테스트, macOS/Linux는 best-effort ([자세히](#플랫폼-지원-platform-support)) |
| Native AOT | 지원 (`IsAotCompatible`) |

## 설치 (Install)

```
dotnet add package AvaloniaRichEditor
```

## 빠른 시작 (Quick start)

두 컨트롤은 같은 네임스페이스에 있습니다:

```xml
<Window xmlns="https://github.com/avaloniaui"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        xmlns:rte="using:AvaloniaRichEditor.Controls">
```

### 완성된 편집기

`RichEditorView`는 편집기에 서식 툴바, 쪽·확대 칸, 내보내기·가져오기·인쇄 단추, 상태 표시줄을 붙인 것입니다.
쪽 보기로 열립니다.

```xml
<rte:RichEditorView x:Name="View" />
```

```csharp
using AvaloniaRichEditor.Controls;

// .flow 패키지(JSON과 그림을 묶은 zip) 열기·저장
await using (var input = File.OpenRead("report.flow"))
    await View.Editor.LoadPackageAsync(input);

await using (var output = File.Create("report.flow"))
    await View.Editor.SavePackageAsync(output);

// PDF로 내보내기 — 글자를 고르고 찾을 수 있고, 쓰인 글자만 추린 글꼴을 넣음
await using (var pdf = File.Create("report.pdf"))
    View.Editor.SavePdf(pdf);

View.IsReadOnly = true; // 보기 전용: 선택·복사·찾기는 되고 편집은 안 됨
```

`View.Editor`는 아래의 `RichEditor`이고 `View.Toolbar`는 툴바입니다. 뷰가 전달하지 않는 것은 이 둘로 다룹니다.
전체 호스트 예는 [`samples/AvaloniaRichEditor.Demo`](samples/AvaloniaRichEditor.Demo)에 있습니다.

### 내 화면 안의 편집 상자

`RichEditor`만 쓰면 툴바도 종이도 없이, 텍스트 상자처럼 제 폭에 맞춰 문서를 흘립니다. 서식은 단축키, 오른쪽 클릭
메뉴, 또는 내 단추에서 부르는 메서드로 넣습니다.

```xml
<rte:RichEditor x:Name="Editor" MinHeight="120" />
```

```csharp
using Avalonia.Media;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;

// HTML·JSON 불러오기와 다시 읽기
Editor.LoadHtml("<p>Hello <b>world</b></p>");
string html = Editor.ToHtml();
string json = Editor.ToJson();

// 내 툴바 단추
BoldButton.Click  += (_, _) => Editor.ToggleBold();
TableButton.Click += (_, _) => Editor.InsertTable(3, 4);

// 변경에 반응하기
Editor.TextChanged      += (_, _) => MarkDirty();
Editor.SelectionChanged += (_, _) => UpdateButtons();

// 모델을 코드로 직접 고쳤다면 에디터에 알리기
Editor.Document!.Blocks.Add(new Paragraph { Inlines = { new Run { Text = "Added by code" } } });
Editor.NotifyDocumentChanged();

// 겉모양
Editor.DefaultForeground = Brushes.WhiteSmoke;                       // 제 색이 없는 글자(어두운 테마)
Editor.FontFamilyChoices = new[] { "Segoe UI", "Arial", "맑은 고딕" }; // 툴바의 글꼴 목록
```

툴바만 필요하고 뷰의 나머지는 필요 없다면, 따로 쓰는 `RichEditorToolbar`의 `Target`을 내 `RichEditor`로 지정하면
됩니다.

## 기능 (Features)

<p align="center">
  <img src="docs/images/screenshot-text.png"
       alt="같은 문서에서 글자 서식, 네 가지 문단 정렬, 중첩된 글머리표·번호 목록을 보여 주는 화면"
       width="620">
</p>

### 쪽·인쇄·PDF

- 워드식 **쪽 보기**: `PageSize`(A4/A3/A5/B4/B5/Letter/Legal/Tabloid 또는 Continuous), `PageOrientation`,
  `PageMargin`(네 방향, mm), 줄 경계에서 쪽 나누기, 머리글·바닥글·쪽 번호
- 쪽 설정은 **문서와 함께 저장**되고(`FlowDocument.PageSetup`) 불러올 때 다시 적용됩니다
- `RichEditor`만 쓰면 어떤 문서든 제 폭에 맞춰 흘리고, 종이 설정은 인쇄와 저장을 위해 그대로 둡니다
- **인쇄와 PDF**: 쪽 단위 렌더링(`RenderPrintPage`)과 PDF 내보내기(`SavePdf`) — 글자를 고르고 찾을 수 있고 글꼴은
  쓰인 글자만 추려 넣습니다. Skia 백엔드가 없으면 래스터 PDF로 만듭니다

### 표

- 셀 병합(colspan/rowspan), 열·행 크기 조절, Tab으로 셀 이동
- 셀은 **완전한 블록 컨테이너**: 여러 문단, 그림, 구분선, **중첩 표**(32단까지)
- **인라인 표**(한글의 "글자처럼 취급"): 표가 그림처럼 글줄 안에 흐르면서도 그대로 편집됩니다. 블록·인라인 전환은
  오른쪽 클릭 메뉴에서
- **끌어서 크기 정해 넣기**: 격자에서 행 × 열을 고른 뒤 문서 위를 끌어 크기를 정합니다
- 셀 세로 정렬, 표(테두리를 잡고)나 그림을 끌어 옮기기(`Ctrl`을 누르면 복사)
- 엑셀 등 탭으로 나뉜 글자는 표로 붙고, 표 안에서는 그 표의 셀을 채웁니다

### 글자·문단·목록

- 굵게·기울임·밑줄·취소선, 글꼴과 크기, 글자색과 형광펜, 하이퍼링크
- 정렬, 들여쓰기, 제목, 인용, 수준마다 따로 번호를 세는 중첩 글머리표·번호 목록
- 줄 간격은 한글처럼 글자 크기에 대한 비율(기본 160%)
- RTF·JSON·호스트가 준 **탭 위치**(`Paragraph.TabStops`): 왼쪽·가운데·오른쪽·소수점, 점선·붙임표·밑줄 채움선. 워드와 같은
  규칙으로 배치합니다. 설정 창과 눈금자는 없습니다
- 한글과 그 밖의 한중일 입력을 위한 **IME** — 조합 중인 글자를 캐럿 자리에 보여 줍니다

### 그림

- 블록 그림과 글 안에 흐르는 작은 인라인 그림 — 넣기, 모서리·변 잡고 크기 바꾸기, 바꾸기, 저장, 대체 텍스트

### 편집

- 실행 취소/다시 실행, 찾기 막대가 있는 찾기·바꾸기(`Ctrl+F` / `Ctrl+H` / `F3`), 서식 복사. 찾기 막대는 화면을 직접 짜는
  앱을 위해 따로 쓰는 컨트롤(`RichEditorFindBar`)로도 있습니다
- **워드 표준 단축키**를 표 하나(`RichEditorShortcuts`)에 두고 키 처리·메뉴·툴바 툴팁이 함께 읽습니다 — 서식,
  제목 `Ctrl+Alt+1..6`, 정렬 `Ctrl+L/E/R/J`, 목록, 줄 간격, 들여쓰기, 글자 크기 등
- 개체마다(글자, 링크, 그림, 표, 셀) 캐럿 상태를 반영하는 오른쪽 클릭 메뉴

### 호스팅

- 호스트가 자기 툴바·메뉴에서 부를 명령: 서식 토글, `CopyAsync`/`CutAsync`/`PasteAsync`,
  `SelectAll`/`DeleteSelection`, 표 행·열 명령, 링크 편집, 그림 넣기
- 링크가 열리기 전에 오는 `HyperlinkClicked`: 자체 스킴을 직접 처리하거나 `Handled`로 브라우저가 열리는 것을 막기
- `Run.Tag` / `SetRunTag`: 글의 한 부분에 다는 호스트의 표식. 편집·실행 취소·에디터 안 복사에서 유지됩니다(저장은 호스트 몫)
- `IsReadOnly`로 보기 전용, `Allow*` 플래그로 기능(그림, 표 등) 끄기
- 저장 확인·빈 문서 화면을 위한 `IsModified`, `IsDocumentEmpty`, `TextChanged`
- `ToolbarLevel`(Auto/Minimal/Normal/Maximum)로 툴바에 보일 양 정하기
- 메뉴·툴바·대화상자의 **현지화** 내장(영어·한국어·스페인어, 언어 추가 가능)

## 문서 교환 (Interchange)

| 형식 | 읽기 | 쓰기 | 참고 |
|---|---|---|---|
| JSON / `.flow` | ✓ | ✓ | 손실 없음. `.flow`는 JSON과 그림을 묶은 zip. [사양서](docs/DOCUMENT_FORMAT.md) |
| HTML | ✓ | ✓ | 글·서식·목록·그림·표(인라인 표 포함). 쪽 설정·행 높이·탭 위치는 담지 않음. 리치 클립보드 형식이기도 함 |
| RTF | ✓ | ✓ | Word·한글용. 빈틈: 인라인 표는 블록 표로 가고, 그림 대체 텍스트는 쓰지 않으며, 인용은 그쪽에서 왼쪽 테두리로 보임(그쪽에서 다시 저장하지 않은 파일이면 인용으로 되읽음). 각주는 문서 끝의 글로 읽음 |
| PDF | | ✓ | 추린 글꼴을 쓰는 벡터 글자 |
| 일반 텍스트 | ✓ | ✓ | 클립보드 |

- **클립보드**: 에디터 안에서 복사하면 구조를 그대로 지킵니다. 밖으로는 HTML(Windows에선 `CF_HTML`)과 일반
  텍스트를 내보내고, 붙여 넣기는 HTML·RTF·그림·탭으로 나뉜 글자를 받습니다. 워드가 VML로 붙이는 그림은 읽지 못합니다.
- 붙여 넣거나 연 HTML의 **웹 그림**은 http(s)로 공개 주소에서만 받고 시스템 프록시를 쓰지 않습니다.
  `AllowRemoteImagesOnPaste = false`로 끕니다.
- **[WinUIRichEditor](https://github.com/centwon/WinUIRichEditor)**는 같은 편집기의 WinUI 3판입니다. 같은 JSON과
  `.flow` 파일을 읽고 쓰므로, 한쪽에서 저장한 문서를 다른 쪽에서 엽니다.

## 플랫폼 지원 (Platform support)

이 컨트롤은 Avalonia의 크로스 플랫폼 API를 씁니다. P/Invoke는 두 곳뿐입니다. Windows 전용 시스템 글꼴 조회(다른
플랫폼에선 건너뜀)와 PDF 내보내기의 HarfBuzz 글꼴 추리기(Avalonia.Skia가 이미 싣고 있는 네이티브 라이브러리)입니다.

**Windows**에서 개발·테스트합니다. CI는 Windows·macOS·Linux에서 빌드·테스트하지만, 실제 macOS·Linux 기기에서의
동작(글꼴, IME, 네이티브 클립보드)은 **best-effort**이며 신고를 받아 고칩니다.

- 글꼴을 가정하지 않습니다. 글자는 `DefaultFontFamily`로 대체되고, 툴바의 글꼴 목록은 `FontFamilyChoices`에서
  옵니다. 둘 다 대상 플랫폼과 언어에 맞게 지정하세요.
- 클립보드 HTML은 형식으로 찾고 Windows `CF_HTML` 머리말을 처리합니다. 다른 플랫폼의 일반 `text/html`은 그대로 통과합니다.

## 접근성 (Accessibility)

에디터는 자동화 피어(`AutomationControlType.Edit`와 `IValueProvider`)를 노출하므로, 화면 낭독기가 글을 읽고 바꿀 수
있습니다. Avalonia 기본 `TextBox`와 같은 수준입니다(Avalonia 공개 자동화 모델에는 아직 텍스트 범위 패턴이 없습니다).
뷰에서 `AutomationProperties.Name="..."`이나 `LabeledBy`로 이름을 붙여 주세요.

## 만든 방식 (How it's built)

에디터는 Avalonia의 `TextLayout` 위에 C#으로 처음부터 작성했습니다. WPF `RichTextBox`/`FlowDocument`의 생각을
옮기는 데서 출발했는데, WPF의 레이아웃 엔진(PTS)은 비관리형 C++이라 WPF 밖에서는 쓸 수 없습니다. 그래서 레이아웃,
렌더링, 히트 테스트, 선택, 쪽 나누기, IME를 모두 이 라이브러리가 직접 구현하며, 문단마다 하나의 `TextLayout`이
그리기·캐럿·히트 테스트의 유일한 기준입니다.

파일별 지도는 [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)에 있습니다.

## 문서 (Documentation)

| | |
|---|---|
| [문서 형식 사양서](docs/DOCUMENT_FORMAT.md) | JSON 문서 형식과 `.flow` 패키지 |
| [변경 기록](CHANGELOG.md) | 릴리스 이력 |

API 문서는 XML 문서로 패키지에 들어 있어 IntelliSense가 모든 공개 멤버를 보여 줍니다.

## 빌드 (Building)

```
dotnet build AvaloniaRichEditor.slnx
dotnet run --project samples/AvaloniaRichEditor.Demo/AvaloniaRichEditor.Demo.csproj
```

| 경로 | 내용 |
|---|---|
| `src/AvaloniaRichEditor` | 컨트롤 라이브러리(`Controls`, 문서 모델 `Documents`, `Formatters`). NuGet 배포 대상. |
| `samples/AvaloniaRichEditor.Demo` | 데모 앱: 뷰, 샘플 문서, 개발용 하네스. |
| `tests/` | xUnit v3: 모델·포매터, 헤드리스 컨트롤 테스트, 실제 Skia 렌더 테스트. |

## 기여 (Contributing)

이슈와 풀 리퀘스트는 [github.com/centwon/AvaloniaRichEditor](https://github.com/centwon/AvaloniaRichEditor/issues)에서
환영합니다. 상호 운용 신고가 특히 도움이 됩니다. 문서가 Word·한글·브라우저에서 이상하게 보인다면, 그것이 이 프로젝트의
테스트로는 볼 수 없는 유일한 종류의 결함입니다.

## 라이선스 (License)

[MIT](LICENSE) © 2026 centwon. [Avalonia](https://github.com/AvaloniaUI/Avalonia)와
[HtmlAgilityPack](https://html-agility-pack.net/)(둘 다 MIT)에 의존합니다. [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)를
참고하세요.
