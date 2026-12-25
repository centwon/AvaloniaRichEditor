# Avalonia RichTextBox Port — Roadmap & Status

WPF `RichTextBox`/`FlowDocument`를 **순수 C# + Avalonia `TextLayout`**로 바닥부터 이식한다(PTS 없이 렌더·레이아웃·
히트테스트·선택·IME 직접 구현).

- 날짜별 상세 작업 로그(Phase·N·마일스톤·라운드2~32 원문) → [`docs/roadmap-archive.md`](docs/roadmap-archive.md)
- 릴리스별 변경 → [`CHANGELOG.md`](CHANGELOG.md) · 엔진 규칙 → [`CLAUDE.md`](CLAUDE.md)

이 파일은 **지금 상태 · 남은 일 · 아직 유효한 결정/교훈**만 둔다. 끝난 라운드의 경과는 아카이브로 옮긴다.

---

## ✅ 현재 상태 (2026-12-25)

- **캐럿 깜빡임과 PDF의 그림**(2026-12-25, 브랜치 `claude/speed-candidates`, WinUI 쪽에서 먼저 고친 둘. 공개 API 변경 없음). 테스트 `CaretBlinkRenderTests`·`PrintedPicturesTests`, 고친 곳을 하나씩 되돌려 빨강을 확인했다.
  - **캐럿은 제 비주얼이다**(`_caretVisual`, `CompositionSolidColorVisual`). `Render`가 자리(`_caretBar`)를 기록하고 `ShowCaretVisual`이 옮긴다. `Render` 안에서는 `InvalidateVisual`을 부를 수 없지만 컴포지션 비주얼은 고칠 수 있고 같은 프레임에 나간다.
    `ClipToBounds = false`여야 한다 — 확대하면 화소에 걸친 가장자리가 잘린다. 단색이 아닌 브러시는 전처럼 글과 함께 그리고, 그때만 깜빡임이 전체를 다시 그린다.
  - ⚠ 전에는 0.5초마다 전체를 다시 그려서 **다시 그리기를 잊은 코드가 가려졌다**. 이제 보이는 것을 바꾸면 반드시 `InvalidateVisual()`이나 `InvalidateMeasure()`를 불러야 한다. `WhateverChangesTheView_AsksForARepaint`가 무작위 명령·속성·포인터로 이것을 찾는다
    (`RICHEDITOR_REPAINT_SEEDS`·`RICHEDITOR_REPAINT_FROM`). 하나를 찾아 고쳤다: 표 경계·손잡이·링크를 누르면 표 앞의 캐럿이나 그림의 테가 남던 것(`OnPointerPressed`).
  - **인쇄용 그림은 쪽마다 놓는다**(`ImageDisplayCache.NextPage`): 바로 앞 쪽까지만 남긴다(행이 쪽을 넘으면 두 쪽이 같은 그림을 그린다). 문서에 여러 번 나오는 그림은 끝까지 둔다(`_printedAgain`) — Skia는 비트맵 객체마다 그림을 한 번 넣으므로,
    놓았다가 다시 풀면 PDF에 두 번 들어간다. 시작과 끝은 `BeginPrint`·`EndPrint`.
  - 잰 값(한 기계): 실제 창에서 깜빡임 한 번의 프로세서 시간 3.1 → 2.2 ms(확대 125%는 4.5 → 2.5 ms), 사진 40장 PDF의 늘어난 메모리 782 → 134 MB(파일 12,049 KB로 같다, 저장 10.0 → 10.9초). 비트맵으로 그리는 쪽 이미지는 183 → 76 MB.
    헤드리스에서 깜빡임은 12~14 → 5~6 ms인데, 다른 곳의 2×20 점 하나가 색을 바꿔도 같은 5~6 ms다(시험 창이 화면을 만드는 몫).
- **글자 배경색을 RTF에서 Word와 한글 모두에**(2026-12-25, 브랜치 `claude/speed-candidates`, 두 레포에서 함께. 테스트 `RtfTextBackgroundTests`). 쓰기: Word 형광펜의 16색(`IsWordHighlight`)은 `\highlightN`, 나머지는 `\chshdng0\chcbpatN`.
  읽기: `TextBackground` — 형광펜이 음영 위, 음영은 `\chshdng`(1/100 %)만큼 `\chcfpat`를 `\chcbpat`에 섞은 색(Word의 "문자 음영" 단추는 `\chshdng1500\chcfpat0\chcbpat0`). 실측(Word 16·한글 2024·RichEdit): Word는 `\highlight`를 16색으로 바꾸고,
  한글은 둘 다 제 색이며 스스로는 `\chcbpat`를 쓰고, RichEdit은 `\highlight`만 읽는다. ⚠ `\chcbpat0`은 한글에서 **검정**이다. ⚠ 한글은 그룹 밖의 글에 앞 문단의 음영을 이어 그리므로 글머리표 앞에 `\plain`을 쓴다(`WriteListMarker`).
  함께 고친 것: 반투명 색이 투명도를 잃고 나가 옅은 회색이 검정이 되던 것(`ColorIndex`). 읽지 않는 것: 문단(`\shading`)·셀(`\clshdng`)의 무늬 비율.
- **1.5.0에 더한 동작 — WinUI 쪽에서 사용자가 정한 것과 같게**(2026-12-25, 브랜치 `claude/1.5.0-same-decisions`, 공개 API 변경 없음). 테스트 `Release15DecisionTests`(두 레포에 같은 이름), 퍼즈 `RandomDocuments_KeepWhatRtfCarries`,
  `FixedSpaceFindRenderTests`. ① Shift+Delete·Ctrl+Insert·Shift+Insert(`RichEditorShortcuts`의 별칭, 메뉴 표기는 그대로), 표 안의 Ctrl+Tab. ② 그림·표를 선택했거나 표 앞뒤의 캐럿(`_caretBlock`)이면(`HoldsObject`) 글자 서식은
  아무 일도 않고, 문단 명령은 글 줄에 든 것의 문단에만(`HeldObjectHost`). 아무 일도 안 할 때도 `StatusChanged`를 올린다 — 툴바의 칸·단추가 고른 값에 남지 않게. ③ 첫 글자 앞에서 끝난 문단은 문단 명령의 대상이 아니다
  (`TextRange.OnlyEndsBefore`; 문서·셀의 빈 마지막 줄은 대상). ④ 찾기는 U+00A0을 보통 공백과 같게 본다(`Searched`). ⑤ RTF에 문단 여백·인용·제목 수준·행 높이·표 들여쓰기를 쓰고 읽는다. 인용은 왼쪽 테두리 + `{\*\arquote}`,
  셀에서는 막대가 셀 안쪽 여백에 들어가야 Word가 그린다(`\brsp40`, `\trgaph108`). 문단 서식은 그룹을 따르고(`OpenGroup`·`CloseGroupFormat`), Word 목록의 `\sa160`은 `\contextualspace`로 지운다(`CloseUp`).
  `\trleft`를 읽어 첫 열의 폭과 표 들여쓰기를 바로잡는다(`MakeTable`). 옮기다 고친 예전 결함: 셀에서 글 줄에 든 표 뒤의 글이 다음 문단과 붙던 것, 나란한 두 표가 하나가 되던 것, 우클릭이 선택한 인라인 그림·표를, Ctrl+방향키·Home·End가 표 앞의 캐럿을 놓지 않던 것.
  임의 문서 1,500개를 두 레포로 쓰고 서로 읽혀 보니 내용과 서식이 같다(남은 차이는 빈 문단의 빈 런뿐). Word 자동화 확인은 WinUI 쪽 출력으로 했고, 이쪽 출력과 한글(HWP)은 확인하지 않았다.
- **WinUI 쪽 12-25 감사의 나머지 결함을 대조했다**(2026-12-25, 같은 브랜치). 항목마다 여기서 재현해 보고 있는 것만 고쳤다. 테스트 `EditingAudit20261225Tests`·`FormatAudit20261225Tests`(두 레포에 같은 이름, 여기서 이미 맞던 것은 "Control"). 규칙이 된 것:
  ① RTF 표는 행의 `\cellx`로 격자를 만들고(`BuildFromGeometry`), 셀은 **앞 셀이 끝난 곳에서** 시작한다 — 제 경계만 보고 놓으면 다른 셀 위에 놓여 글이 사라진다. 덮인 셀의 글은 `MergeCells`가 넘겨받는다. ② 끝나지 않은 셀·행의 글은 `CloseNested`가 바깥으로 올린다.
  ③ 우클릭은 `SelectionHolds`로 선택 위인지 가린다. ④ 그림·표를 지우는 곳은 모두 `RemoveBlockToGap`. ⑤ 인라인 그림의 크기는 `CapToLine`, 바꾸기는 `ReplacePicture`. ⑥ ↑/↓는 먼저 옆 문단의 가까운 줄로 간다(`LineBeside`).
  해당 없음으로 본 것: 화면 밖 건너뛰기에서 줄보다 큰 글자가 잘리는 것(여기는 위아래로 한 화면씩 여유를 둔다), 화면 읽기 도구·인쇄 창·IME·AltGr 항목(플랫폼이 다르다). 임의의 RTF 표 낱말 12만 가지를 두 레포로 읽혀 결과가 같고 잃은 글이 없음을 확인했다.
  ⑦ PageDown/PageUp은 나아갈 줄이 없을 때만 화살표처럼 한 줄 가고(`MoveByLine`), 문서 끝에서는 움직이지 않는다. 단위 2,507 + 렌더 136 통과, 왕복 퍼즈 1,500시드, 경고 0.
- **화면 확인과 실제 Word·한글 파일**(2026-12-25, 같은 브랜치): 데모를 화면 제어로 직접 써 보았다 — 큰 그림을 지나는 PageDown/PageUp, 그림을 지운 자리의 캐럿, 우클릭과 선택, 끌기 중 Esc, 넓은 웹 표 붙여넣기, 가로 문서의 인쇄 미리 보기.
  두 레포에서 함께 고친 것: ① `<col>` 없는 HTML 표의 열 너비(`StatedWidth`) ② 붙여 넣은 넓은 웹 표(`FitWebTables`; 셀 안의 표는 `FitNested`) ③ 글보다 넓은 표의 오른쪽 테두리(쪽의 클립을 종이 끝까지). 데모의 인쇄 미리 보기는 가로 쪽이 창보다 넓으면 옆으로 스크롤한다.
  Word 16과 한글 2024에서: 두 프로그램이 만든 RTF를 WinUI 쪽과 똑같이 읽고, 이쪽 RTF를 붙이거나 열면 글·목록·병합·열 너비·그림이 남는다. 중첩 표는 한글이 풀어 버린다(Word의 RTF도 그렇다).
- **RTF 줄 간격은 Word와 한글이 다른 단위로 읽는다**(두 레포에서 함께 고침, 테스트 `HangulLineSpacingTests`). `\slN\slmult1`이 Word에는 글꼴 줄 높이의 배수(여기의 % = N/200), 한글에는 글자 크기의 %(N/240)다.
  읽기: 한글의 RTF는 `\kis94`로 시작한다 → N/240. 쓰기: 문단에는 Word의 값, **마지막 런의 그룹 안에** 한글의 값(`RtfWriter.PlanSpacing`). Word는 그룹이 닫히면 버리고 한글은 남긴다. 조건(한글 2024·Word 16 실측):
  그룹 밖의 글이 앞에 있고 그 사이에 `\line`이 없을 것(첫 런은 `{}` 없이 나가고, 런이 하나면 마지막 글자 앞에서 나눈다), 표 뒤에는 `\pard\plain`, 표 앞에는 `\pard`(둘 다 없어서 한글이 앞 문단의 간격을 쓰고, 맨 앞의 표를
  글로 풀었다). 1.4.1 이하를 위해 `{\*\arpsl\slN\slmult1}`로 Word의 값을 한 번 더 적는다. 한계: 빈 문단과 한 글자·링크 하나뿐인 문단은 한글에서 133 %.
- **1.5.0 준비 — 동작 변경 6건**(2026-12-24, 사용자 결정: 감사 §7의 A~F 권장안, G는 지금 규칙 유지): A 새 편집기는 빈 문서로 시작(`SetCurrentValue` — 바인딩·스타일이 여전히 이긴다). B 메뉴의 행/열 삭제는
  선택 범위 전체(`TableDeleteRows`/`TableDeleteColumns`, 모두 고르면 표를 지움), 공개 명령은 한 줄 그대로. C 열을 더해 본문·셀 폭을 넘으면 비례로 줄임(`FitColumns`, 이미 넘던 표는 그 폭 유지). D RTF 각주·미주는 제 파서로 읽어
  (`ReadNote`) 문서 끝에 모으고 `[n]`으로 표시. E 툴바에서 바꾼 용지·방향·여백만 "수정됨"(`EditDocumentPageSetup`). F PDF의 불투명한 그림은 JPEG 품질 95. 포트는 A~E(F는 해당 없음 — Windows PDF 프린터).
  테스트 `Release15BehaviourTests`, `PdfPictureCompressionTests`. 데모에서 화면으로 확인(12-25): 행·열 여럿 삭제와 되돌리기, 꽉 찬 표에 열 추가, 각주 RTF, 용지 바꾸기, PDF 내보내기, 모두 선택 위에 치고 되돌리기.
- **전수조사(라운드 37)에서 찾은 결함과 성능 수정**(2026-12-23, 미릴리스 — 공개 API 변경 없음): 목록·상태는 [`docs/audit-2026-12-23.md`](docs/audit-2026-12-23.md), 겪던 일은 CHANGELOG `[Unreleased]`.
  규칙이 된 것: ① 선택 위에 친 글자는 새 Undo 단계(`PushUndoTyping`), 새 역사는 `StartNewHistory`. ② 표 블록 캐럿에서 글을 넣는 명령은 먼저 `DismissBlockCaret`. ③ 높이는 내용 서명과 폭만의 함수라
  Undo/Redo·`NotifyDocumentChanged`가 넘겨받는다(`_carriedHeights`) — 높이에 영향을 주는 속성을 더하면 `ParagraphSig`에 꼭 넣을 것. ④ 셀 그리기도 화면 밖을 건너뛴다(`OutsideDrawn`, 캐럿이 있는 셀은 예외) —
  그리면서 등록하는 자리(`_nestedTableRects`, `_cellImageRects` 등)는 화면 근처 것만 있다. ⑤ HTML 그림은 크기만 읽고 디코드를 남기지 않는다. ⑥ 인쇄용 그림은 따로 풀고 버린다(`_printImages`).
  테스트 `Round37*Tests`, `LocalImagePathTests`. 화면에서 직접 확인은 아직.
- **HTML 줄바꿈의 서식 · 문서를 연 뒤의 툴바와 스크롤**(2026-12-22, 미릴리스 — 공개 API 변경 없음): 실기 확인에서 찾았다. ① `<br>`과 `<li>` 안 블록 사이 줄바꿈이 둘레의 글자
  서식을 받지 않아 큰 글자 문단의 줄 머리 커서가 10pt로 보였다. 빈 줄도 제 크기를 지킨다(`DropClosingBreak`가 그 줄바꿈을 비워 쓴다). ② 문서를 넣어도 `StatusChanged`가 오지 않아
  툴바가 앞 문서의 값에 머물렀다. ③ `RichEditorView`가 앞 문서의 스크롤 자리에 남았다(`DocumentOpened`, Undo/Redo 제외). 포트도 ①·③을 같이 고쳤다. 테스트 `LineBreakFormatTests` 11건.
  두 데모에서 정상 확인(2026-12-23). 그때 찾은 것: 빈 문단의 줄 높이와 커서가 빈 런의 크기를 무시하고 기본 크기로 그려졌다 — 첫 글자가 받을 크기로 잰다(`TypedSizeAt`, 셀·조합 글자 포함.
  포트의 `EmptyLinePt`와 같은 규칙). 테스트 `EmptyLineSizeTests` 8건.
- **Enter가 글자 서식을 이어받는다**(2026-12-23, 미릴리스 — 공개 API 변경 없음, 포트와 함께): 분할 뒤 비게 된 쪽의 빈 런을 서식 없이 만들던 것. 나누기 전에 커서 서식(`CaretFormatRun`)을 떠 둔다.
  제목 다음은 본문, 링크는 끊는다. 테스트 `EnterKeepsFormatTests` 6건. 두 데모에서 정상 확인.
- **실기 확인(2026-12-22, 화면 제어로 직접)**: 쪽 마지막 줄, 같은 말로 바꾸기와 오래 미뤄 둔 항목 — 인라인·셀 안 표 테두리 선택(Delete·Undo, 화면 튐 없음), 셀 블록 Ctrl+X, 여러 문단 Tab,
  글 끌어 옮기기·Ctrl 복사(#92), 쪽 보기의 행 크기·그림 클릭·빈자리 클릭·빈 곳 표 그리기 — 정상.
- **쪽 마지막 줄의 아래쪽 잘림**(2026-12-22, 미릴리스 — 공개 API 변경 없음): 줄 간격이 약 133%보다 좁으면 글자가 줄 상자 아래로 넘치는데 쪽의 잘림 영역이 그 상자에서 끝나, 마지막 줄의 아래가 잘렸다(30pt "gj" 100%에서 12px).
  잘린 몫은 이어지는 문단이면 다음 쪽 맨 위에 나타났고, PDF에는 그 줄이 두 쪽에 다 들어갔다. 이제 쪽마다 제 줄만 그리고(`DrawParagraphLines`), 넘치는 마지막 줄은 종이 끝까지 허용하는 잘림 영역으로 나중에 한 번만 그린다
  (`FlushPageBottomLines`). 쪽 보기 두 가지·인쇄·PDF 모두. 쪽 나눔과 줄 사이 거리는 그대로. 테스트 `PageBottomLineRenderTests`·`ALineAtAPageBreak_IsWrittenOnce`. 남은 것: 표 셀 안의 글은 예전대로(행이 쪽 끝에 닿고 넘침이 셀 여백 5px보다 크면 잘린다).
- **같은 말로 바꾸기**(2026-12-22, 미릴리스 — 공개 API 변경 없음, 포트와 함께): 사용자 결정 — 경고 없이, 이미 바꿀 말 그대로인 곳은 세기만 하고 건드리지 않는다(`AlreadyReads`, 찾은 곳마다 비교). 전에는 지웠다 다시 넣어 서식을 잃고 빈 Undo 단계를 남겼다. `FindReplaceAuditTests` 2건, 명령 행렬에 `ReplaceAll-same` 추가. 단위 1,958 + 렌더 94 통과.
- **포트 전수 검토에서 나온 공유 결함 수정**(2026-12-22, 미릴리스 — 공개 API 변경 없음): 포트가 파일을 하나씩 읽어 찾은 결함(포트 PR #110)을 같은 시나리오의 테스트로 이쪽에서 돌려, 빨강인 것만 고쳤다. 목록은 CHANGELOG `[Unreleased]`.
  ① 형식: 가져오기 칸 채움의 문서 전체 한도(`ImportCellBudget`), HTML 빈 줄·블록 경계·끝 `<br>`, RTF 문단 속성 이어받기·목록표(`\listtable`/`\listtext`/`\pntext`)·중첩 표 속성, 잘린 중첩 표가 다음 표로 넘어가던 것(`FinalizeTable`), 셀 안에서 표 뒤에 오는 마지막 문단의 정렬·들여쓰기(셀을 닫기 전의 `\pard`가 지웠다 — 포트에도 같은 코드가 있다).
  ② 편집: 링크 전체 편집(`ChangeLink` 한 곳으로 — 캐럿·우클릭·`TrySetHyperlinkAt`), 문단 명령의 대상은 `TextRange.Covered()`, 서식 복사·Tab·바꾸기·표 그리기·반쪽 크기, 용지를 바꿔 여백이 안 맞으면 기본값.
  ③ 툴바·저장·접근성: 줄 간격 칸, 보이는 값 다시 고르기(`ReapplyOnRepick`), 저장 중 편집(`EditStamp`), 인코딩 판별, `SetValue`가 Undo 되는 편집. `Esc`가 줄 간격을 적용하던 것과 `TrySetHyperlinkAt`가 조각만 바꾸던 것은 옮기다 찾았다.
  확인: 새 테스트 102건 중 78건이 수정 전 코드에서 빨강(나머지는 대조군), 단위 1,956 + 렌더 94 통과, 왕복 퍼즈 9,000시드, 편집 퍼즈 80시드(101–180), 한글·Word 클립보드 RTF 3개의 두 번 왕복 동일. 실기 확인은 아직.
- **실기 확인 — 12-18 감사 수정과 포인터 제스처**(2026-12-19, 미릴리스): 두 데모를 자동 조작(computer use)으로 — 끌기 중 포커스 전환·읽기 전용 전환·IME 조합 중 클릭·표 그리기, Word·한글과의 탭 붙여넣기 왕복. Esc 취소 항목은 사용자가 직접 확인(합성 Esc는 Claude 앱의 턴을 끊어서). 전부 통과, 결함 **3건**은 고침:
  ① 창보다 짧은 문서가 편집기 여백(12+12 px)만큼 스크롤되어, 아래로 스크롤한 뒤 짧은 파일을 열면 첫 줄이 잘림 — PR #129. ② 열·행·그림 크기 조절 뒤 툴바 Undo 버튼이 다음 캐럿 이동까지 꺼진 채 — PR #130. ③ .NET(WinForms) 클립보드 RTF 끝의 NUL이 보이지 않는 U+0000 하나 든 문단이 됨(Word가 넣은 RTF는 해당 없음) — PR #130, 포트 PR #108.
  포트만: 버튼을 누른 채 다른 창이 앞으로 와도 끌기가 놓을 때까지 이어지던 것(WinUI는 누르는 동안 캡처를 놓지 않음) — 포트 PR #109로 이 레포와 같은 동작.
- **전수 감사 — Undo/Redo 대칭 · 글자 단위 · 호스트 재진입 · 읽기 전용/기능 플래그**(2026-12-18, 미릴리스 — 공개 API 변경 없음): 방법은 측정 먼저 — 퍼즈 2,660시드 × 300스텝(스텝마다 Undo=이전, Redo=이후)과 **명령 × 선택 상태 행렬**(키친싱크 문서의 선택 상태 33개 × 키·공개 API·우클릭 메뉴 약 120개). 결함 **5건** 수정, 전부 빨강 먼저 → 수정 → 되돌려 빨강.
  ① `Document` 대입 뒤 캐럿·선택이 옛 문서에 남아 타이핑이 사라지고 옛 문서가 복사되던 것(이벤트 핸들러에서 문서를 바꾸는 호스트는 그 키 입력을 잃었다) — `OnPropertyChanged`가 새 문서 첫 문단으로 옮긴다. `DocumentSwapCaretTests`.
  ② 아무것도 안 바꾸는 명령의 빈 Undo 단계: 없는 강조·색·링크·태그 지우기, 서식 없는 글의 `ClearFormatting`, 같은 크기·글꼴(선택·캐럿 단어·셀 블록 — `TextRange.WouldChange`), 같은 제목 다시 고르기, 들여쓰기 0인 표의 Shift+Tab·600인 표의 Tab. `NoOpFormatUndoTests`·`NoOpParagraphUndoTests`.
  ③ 줄바꿈 제어 문자(U+000B·000C·0085·2028·2029)가 모델에 그대로 들어가 HTML 왕복에서 공백이 되고 U+2028 줄 끝 클릭이 다음 줄로 가던 것 — 입력 경로 4곳(`TypeText`·평문 붙여넣기·`ReplaceAll`·`ReplaceSelectionText`)이 `NormalizeLineBreaks`로 `\n`으로. `LineBreakCharacterTests`.
  **깨끗했던 것**: Undo/Redo 불일치 0, 한 명령이 두 단계를 쌓는 경우 0, 읽기 전용에서 문서를 바꾸는 명령 0, 기능 플래그를 우회하는 명령 0, 문서·캐럿 없음/분리 상태 예외 0, 서로게이트 쌍을 쪼개는 키·클릭 0, 이모지·결합 문자 형식 왕복 손실 0.
  **남긴 것**: (a) ~~HTML 왕복에서 탭 문자가 공백이 됨~~ → **고침**(같은 날, 사용자 결정): 탭을 `<span style="white-space:pre">&#9;</span>`로 쓰고 리더가 `white-space:pre` span의 글을 그대로 읽는다. 탭 옆 공백은 소프트 줄바꿈 옆처럼 `&nbsp;`(왕복 퍼즈에 탭을 넣자 시드 67·79가 바로 잡았다). 탭 없는 글의 출력은 그대로, 포트도 같은 바이트(포트 PR #104). `HtmlTabRoundTripTests`. (b) ←/→·Backspace가 그래핌 클러스터(ZWJ 이모지·결합 문자·국기) 안에서 멈춤(코드 포인트 단위; 클릭은 클러스터 단위). (c) ~~고아 서로게이트를 찾기 쿼리로 주면 쌍의 절반이 매칭~~ → **고침**(같은 날, `IndexOfWhole` — 쌍을 가르는 매칭은 건너뜀, 찾기·바꾸기·개수·하이라이트 공통; `AuditLeftovers2Tests`). (d) ~~빈 Undo 단계 잔여~~ → **고침**(같은 날): 이미 빈 셀들의 셀 블록 Delete/Backspace와, 표 바로 뒤 Shift+←가 만드는 "글자 하나도 안 덮는" 선택의 삭제. 선택 삭제가 지울 것이 있는지 먼저 본다(`SelectionDeleteIsNoOp`·`TextRange.DeletesNothing`, 셀은 JSON으로 비교) — 없으면 선택만 접고 문서·수정됨 표시는 그대로. `NoOpDeleteUndoTests`. (e) ~~로더로 들어온 U+2028 등~~ → **고침**(같은 날): JSON·`.flow`·HTML·RTF 로더가 만든 문서의 모든 런을 `NormalizeLineBreaks`로, TSV 붙여넣기는 필드 안 줄바꿈 문자를 그 셀의 줄바꿈으로. `LoaderLineBreakTests`. 자동화 피어의 `SetValue`도 같은 날 `NormalizeLineBreaks`를 쓰게 고침. (f) 페이지 설정(`PageMargin`·`PageHeader` 등)은 Undo 단계 없이 문서를 바꾼다(설계).
  상시 테스트: `CommandMatrixTests`(13건, 약 30초)와 퍼즈 `RandomEditSequence_EveryStepUndoesAndRedoesExactly`(20시드). 단위 1,792 + 렌더 94 통과, 경고 0.
- **포인터 제스처를 한 값으로**(2026-12-17, 미릴리스 — 공개 API·동작 변경 없음): 끌어 선택·그림/글자처럼 그림/열/행 리사이즈·개체 끌기·글자 끌기가 bool+대상 필드 열 쌍(`_isResizingColumn/_resizingTable` 등, `_dragUndoPending`·`_dragObject/_dragObjectActive`·`_dragTextArmed/_dragTextActive`)으로 흩어져 놓음·캡처 잃음·모두 취소마다 손으로 비웠다. internal `PointerGesture`(종류+대상, 대상 없이 못 켬, 새 제스처가 앞 것을 끝냄, `Reset()` 하나)로 묶었다. 누름을 넘어 사는 모드 — 표 그리기 대기·포맷 페인터(끌어 선택과 함께 살다 놓을 때 적용)·IME 조합·다음 글자 서식·열린 메뉴 — 와 개체 선택(열·행 리사이즈 중에도 남음)은 따로 둔다. 읽기 전용 전환은 예전처럼 리사이즈만 끝내고 끌어 선택은 이어 간다. `PointerGestureTests` 4건 — 배타성(새 제스처가 앞 것을 안 끝냄)·`Reset`(`UndoPending` 안 비움)·읽기 전용 전환·문서 교체 정리를 일부러 망가뜨리면 각각 이 테스트만 빨강(기존 테스트는 못 잡았다). GUI 확인 끝(2026-12-19, 위 항목).
- **테스트의 비공개 반사 접근 → `internal` 직접 접근**(2026-12-17, 미릴리스 — 공개 API·동작 변경 없음): 테스트 94개 파일의 `BindingFlags.NonPublic` 반사(`GetField`/`GetMethod`/`GetNestedType` + 문자열 이름 헬퍼)를 직접 멤버 접근으로 바꿨다. 라이브러리는 그 멤버들만 `private`→`internal`(한 단어 교체 132줄 — `InternalsVisibleTo`는 이미 있음, `PdfFontSubsetter.PdfObject`/`HarfBuzz`·`RichEditor.TableLayout`/`LayoutEntry` 중첩 타입 포함). 이름을 바꾸면 이제 컴파일러가 잡는다. 남긴 반사는 메타데이터 검사뿐(`HarfBuzz` DllImport 호출 규약, 브러시 스레드 친화성의 정적 필드 열거).

- **HTML 소프트 줄바꿈 뒤 공백 왕복**(2026-12-17, 미릴리스 — API 변경 없음): 퍼즈 시드 20000의 14192·19657(`main` `2b6ee1d`에서도 실패)이 같은 원인이었다. `"\n "`이 `<br/> `로 나가 줄 머리 공백이 HTML에서 접히고, run에 그 뒤가 없으면 `<br>` 뒤 whitespace-only 노드라 리더가 구분자로 버렸다. 따로 있던 `" "` run은 1회차에 `&nbsp;`로 살았다가 리더가 `"\n "`으로 합쳐 2회차에 사라졌다. `PreserveDroppableSpaces`가 줄바꿈 **앞** 공백처럼 **뒤** 공백도 `&nbsp;`로 쓴다. `AuditFix2Tests` 2건(한 run·분리 run), 수정 빼면 2건 빨강. WinUI 포트에도 같은 결함이 있어 같은 수정(centwon/WinUIRichEditor#102, 병합) — 포트 퍼즈 생성기는 이 모양에 안 닿음.
- **HTML 목록 번호 모양 왕복**(2026-12-17, 미릴리스 — API 변경 없음): `HtmlDocumentFormatter.Writer.cs`의 `ListNesting.Sync`가 같은 수준·같은 종류면 열린 `<ol>`을 재사용해, 번호 모양만 다른 이웃 항목(`a)` 다음 `1.`)이 앞 항목의 `list-style-type`으로 돌아왔다. 열린 목록마다 쓴 CSS 값을 기억하고 다르면 닫고 새로 연다(같게 쓰는 마커끼리는 한 목록, 셀도 같은 작성기). WinUI 포트 퍼즈 시드 13779(시드 20000)에서 발견 — 포트 centwon/WinUIRichEditor#101과 같은 수정. `ListMarkerTests` 2건(본문·셀), 수정 빼면 2건 빨강.
- **#115·#116 검토 — 작은 약점 2건**(2026-12-16, 미릴리스): ① `PdfFontSubsetter.FindDictionaryEnd`가 `<ab>>>`처럼 딕셔너리 끝 직전의 16진 문자열 `>`를 닫는 `>>`로 읽어 스트림을 못 찾던 것 — 16진 문자열을 건너뜀(Skia 출력엔 없지만 파서 정확성). ② #115가 `ImageMime.Safe`를 허용 목록으로 좁히며 ICO를 빼 `image/x-icon`이 저장 때 `image/png`로 바뀌던 것 — ICO 두 형식 허용(1.4.1·포트와 같은 바이트, `Detect`는 그대로). `AuditV2FixesTests` 3건.
- **#114 검토 — `Run.Tag`를 저장 형식에서 제외 + `SetRunTag` 추가**(2026-12-16, 미릴리스): #115가 JSON `"Tag"`·HTML `data-are-tag` 출력을 더해 상류만 형식이 늘었다(포트·정본 fixture에 없음 — 바이트 계약 위반). 미게시라 되돌림: Tag는 실행 중 데이터(편집·Undo·앱 내 복사는 `Clone()`이라 그대로 보존), JSON/`.flow`/HTML 출력은 1.4.1과 같은 바이트, 호스트가 쓴 HTML의 `data-are-tag` **읽기**만 유지. 이슈의 실제 쓰임(선택을 GM 전용으로 표시)을 위해 `SetRunTag(string?)` 추가(`SetHighlight`와 같은 경로, 한 Undo). 포트엔 형식 영향 없음 — 구분 공백 서식 상속만 결함 수정으로 백포트 대상. `Issue114ApiTests` 3건.
- **#117 검토 — 릴리스 게이트 BOM 오판 수정**(2026-12-16, CI만): `PublicAPI.Unshipped.txt`가 UTF-8 BOM으로 시작해 `grep -Ev '^\s*(#|$)'`가 `#nullable enable` 헤더를 기호로 셌다 — API를 Shipped로 다 옮겨도 태그 게시가 늘 실패. 첫 줄 BOM을 `sed`로 떼고 검사. 1.5.0 전 Unshipped 10줄(#115) 이동은 여전히 필요.
- **#117 검토 — 툴바 이중 빌드 제거**(2026-12-16, 미릴리스 — API 변경 없음): `OnAttachedToVisualTree`가 무조건 `Build()`해 첫 표시에 두 번, 탭 전환마다 다시 빌드했다. 빌드 입력(언어·대상·읽기 전용·보기 모드·글꼴 목록)을 기억해 분리 중 바뀌었을 때만 재빌드, 아니면 `ApplyFlags()`만. `ToolbarLazyBuildTests` 1건.
- **#117 검토 — 원격 이미지 프록시 우회 차단**(2026-12-16, 미릴리스 — API 변경 없음): `ConnectCallback`은 프록시를 쓰면 프록시 주소를 받으므로, 시스템 프록시 환경에서 사설 IP로 풀리는 호스트가 검사 없이 나가고 사설망 프록시면 원격 그림이 전부 막혔다. `RemoteImageHandler.UseProxy = false`(프록시 전용 망에선 원격 그림이 안전하게 실패). `AuditV2FixesTests` 1건.
- **2차 재전수조사(v2) 회귀·보안·다크테마·CI·문서·테스트 일괄 보완**(2026-12-16, 미릴리스 — API 변경 없음):
  ① PR #116 회귀 2건 수정: `RichEditor.Rendering` 쪽 보기(`IsPaged`) 오프스크린 캐럿 추적(`ResolveOffscreenCaret`) 및 중첩/인라인 표 `IsWithin` 컬링 복구, `ImageDisplayCache` 프레임 단위 고수위 추적(`BeginFrame()`)으로 다중 크기 스래싱·헤더 미인식 재디코드 제거 및 `PictureToDraw` `double` 클램프.
  ② 보안·포매터: `HtmlDocumentFormatter` `SocketsHttpHandler.ConnectCallback` DNS 고정 + `UseCookies=false` + IPv6 Zone ID(`ScopeId != 0`)·특수 대역(`::/96`, NAT64, 6to4, Teredo, Discard)·끝 점(`localhost.`) 차단, `IsTempPath` 전 구간 심볼릭 링크 정규화(`ResolveCanonicalPath`), `RxUnderline`/`RxLineThrough` 앵커+타임아웃, `WalkBlocks` 중첩 인라인 래퍼·`TakeSpace` 스타일 상속, `HtmlDocumentFormatter.Writer` `NaN` 여백 가드, `ImageInfo` JPEG DNL `0xFF 0x00`·ICO `>256` 차단, `RtfDocumentFormatter` `\par`/`\sect`/`\itap`/`\pn` 목적지 가드·`BuildTable` `rowCount`·`ApplyMerges` O(R×C) 단일 병합·`FinalizePict` `TooLargeToDecode`, `DocumentPackage.Load` `EnsureDocumentShape`.
  ③ 코어·크롬·데모·CI·문서: `Alt+Click` 선택 링크 활성화 차단, `SelectAll()`/`FocusDocumentEnd()` `LastDocumentParagraph()` 인라인 표 뒤 텍스트 포함, `FindNext`/`ReplaceAll` 블록 선택 해제·분리 셀 스킵, `PastePlainTextAsync` 세대 번호, `CancelAllInteractiveModes` `_preeditText` 초기화, 직접 `Document =` 대입 시 `_documentLoadGeneration++`, 이미지 블록↔인라인 전환 시 `AltText` 보존, `CanActivateLink` 기준 `HandCursor`/클릭 판정, `RemoveList`/`DeleteBlock`/`SetHyperlink`/`TrySetHyperlinkAt` `NotifyStatus()`. `RichEditorToolbar`·`PrintPreviewWindow` `ThemeVariantScope(Light)` 적용, `OnAttachedToVisualTree` 재구축, `_margin*` null 정리, 표 피커 `Flyout.Opened`+`Post` 포커스, FindBar `Alt+C`/`Ctrl+H`/`Ctrl+F`, `_limitInfo` 재현지화·AA 대비, `BenchHarness` AOT 리플렉션 제거. `.github/workflows/ci.yml` `TreatWarningsAsErrors`·PR `pack`·릴리스 태그/Unshipped 검증 추가. `DOCUMENT_FORMAT.md`·`CLAUDE.md`·`ARCHITECTURE.md`·`Project_Roadmap.md` 동기화.
  `AuditV2FixesTests` + `AuditV2RenderTests` 추가 및 기존 약한 테스트 4건 보강.
- **전수조사 잔여 보안·Medium/Low 세부 결함·성능·현지화 보완**(2026-12-15, **#116 병합** `541029f` — API 변경 없음):
  ① 보안: `HtmlDocumentFormatter` 원격 이미지 자동 리다이렉트 해제·홉별 SSRF 검증(사설/루프백/링크로컬/메타데이터/IPv6 ULA/비http(s)/userinfo 차단), `IsTempPath` 심볼릭 링크·재분석 지점(`ReparsePoint`) 탈출 차단.
  ② 이미지·PDF·포매터·모델: `ImageInfo` OS/2 BMP(`BITMAPCOREHEADER`)·JPEG DNL(`0xFFDC`)·`.ico` 내부 PNG/DIB 크기 파싱(100 MP 우회 차단), `PdfFontSubsetter` 페이지/Form XObject별 `/Font` 매핑 분리, HTML `<p>`/`<h1>`..`<h6>`/`<li>` 인라인 글자 스타일 상속·미디어 포함 제목 크기/굵기·겹친 병합 `EnsureSpanConsistency()`, RTF DIB 팔레트 오버플로 방어·문단 `\cbpat`·검정 셀 배경(`#FF000000`)·셀 후속 문단 `\par \pard\intbl`, `TextRange.CoalesceRuns` `Opacity`/`Overline`/`Baseline` 비교.
  ③ 성능·코어·현지화·접근성: `DrawDocumentBlocks` `_blockStarts` 이진 탐색 스킵(목록 `HardLineBreaks` 되감기·오프스크린 캐럿 보존), `SetListType` O(B+N log N)·단일 줄 제자리 갱신, `SetListType`/`TryAutoList`/표 행·열 명령 `NotifyStatus()` 추가, 비동기 로드/붙여넣기 세대 번호·`InsertImageFromFileAsync` 문서 스냅샷·`TryGetTextAsync` 예외 방어, `UndoManager` Undo+Redo 통합 예산 및 `ImageDisplayCache` 비트맵 합산, `ImageDisplayCache` 크기 오버플로 클램프·대형 비트맵 다운그레이드, `RichEditorAutomationPeer`·파일 대화상자 필터 3개 언어(`en`/`ko`/`es`) 현지화, 표 크기 피커 키보드 조작·찾기 막대 `Alt+C`.
  `AuditRemainingFixesTests` 34건 추가(단위 1,670 + 렌더 93 = 1,763건 전량 통과, 솔루션 경고 0).
- **전수조사 P2 테스트 위생·구조 리팩토링·데모 정리**(2026-12-15, 미릴리스 — API 변경 없음):
  ① 테스트: `LinkLookTests`/`SelectionEditRulesTests` nullable 경고 3건 제거(전체 솔루션 경고 0), `ImageDisplayDecodeRenderTests` `window.Close()` 제거(Headless 수명주기 통일), `UndoBudgetProbeTests` `RICHEDITOR_PERF=1` 환경변수 가드, `InteractionHost` 이전 미해제 호스트 자동 정리 + `Release13AuditTests` `using var` 전환.
  ② 구조·모델·코어: `RtfDocumentFormatter.Writer.cs`·`HtmlDocumentFormatter.Writer.cs` 출력기 분리, `RichEditor.CancelAllInteractiveModes()` 통합, `RichEditor.Formatting.cs` 미사용 `SelectedTopLevelParagraphs` 제거, `ImageBlock`/`InlineImage` `SetImageData` null 가드·`Clone()` `_decodeFailed` 보존, `TableBlock.Extract()` `Skeleton` 전환 및 `Clone()` 중복 `Clear()` 정리, `TableCell` 미사용 `using` 제거.
  ③ 데모: AOT 비호환 템플릿 잔여물(`ViewLocator`, `MainWindowViewModel`, `ViewModelBase`, 미사용 `CommunityToolkit.Mvvm` 참조) 제거, `SampleDocument.RenderPng`·`BenchHarness.MakePng` 비트맵 `using` 해제.
- **전수조사 P1 성능·모델/포매터 정확성·UX/다크테마/접근성·데모·문서 보완**(2026-12-15, 미릴리스 — API 변경 없음):
  ① 성능·메모리: `PagedChrome` `ComputePageBreaks`에서 `_blockStarts` 구축, `ParagraphTextSource.GetTextRun` O(1) 커서+이진 탐색화, `ReplaceAll` 단일 패스화, `RenderPrintPage`/`SavePdf` 후 `TrimLayoutCache`, `RtfWriter` `RawBytes` 우선(즉시 디코드 제거).
  ② 정확성: `TextPointer.CompareTo` 반대칭성 보장, `TextRange.MergeParagraphs` 좀비 빈 런 차단·null/음수 오프셋 가드, `DividerBlock.Indent` JSON 왕복, `MajorVersion` 오버플로 거부, `FromDto` `TableNesting.Flatten`, `MapViewToDoc` 음수 슬라이스 가드, 서식/인쇄/클립보드 API 비유한(`NaN`/`Infinity`) 입력 방어.
  ③ UX·테마·접근성·데모·문서: 다크 테마 툴바 대비 수정, `_spacingBox` 무변경 이탈 시 빈 Undo 차단, `_sizeCombo` 목록 외 크기 해제, 툴바·찾기 막대·`InputDialog` `AutomationProperties.Name` 및 `RichEditorAutomationPeer.SetValue` `IsEnabled` 가드, `InputDialog` placeholder 문맥화, `RichEditorView` `ZoomFactor`→`MinHeight`·`PageMargin`→`ApplyFitWidth`·FindBar 재현지화/읽기전용 동기화, 데모 `PrintPreviewWindow` 미등록 키·용지 크기·`Bitmap`/`PrintDocument` 해제, `TableBlock` 7개 XML `<summary>` 보완·`docs/ARCHITECTURE.md`·`.gitignore` 정리.
  `AuditP1FixesTests` 11건 추가.
- **전수조사 P0 보안·네이티브·에디터·수명주기·RTF 보완**(2026-12-15, 미릴리스 — API 변경 없음):
  ① 보안·네이티브: `PdfFontSubsetter` HarfBuzz `CallingConvention.Cdecl`·NULL 검사·사전 `>>` 뒤 `stream` 판별(`Bitstream*` 폰트 보호), `ColorUtil` ReDoS 제거·앵커·`double` 클램프, `DocumentPackage` 초과/중복 엔트리 총량 상한 강제, JSON/HTML/RTF 25만 셀 행 수 상한(`TableBlock.ImportRows`), `HtmlDocumentFormatter` `FontFamily` 이스케이프 순서·`font-size` `TryFinite`·`SafeHref` 상대경로/위험 스킴·이미지 바이트 상한, `ImageMime` 래스터 6종 허용 목록(`image/svg+xml` 차단).
  ② 에디터·수명주기·상호운용: 인라인 그림 리사이즈 2번째 이동 캐시 무효화, `InlineTable.Clone()`/`InsertInlines` `Table.Parent`·중첩 상한, 읽기 전용 `_caretBlock` 고착 방지, `InsertBlocksAtCaret` 단일 문단 캐럿 유지, 클립보드 임시 `Bitmap` `Dispose`, `_openContextMenu` 닫힘/분리 정리 및 `IsReadOnly` 전환 시 진행 중 드래그 취소, `RichEditorView` 오프스레드 `OnLanguageChanged` 마샬링·`AltGr` 통과, `RichEditorLocalization` 스레드 동기화·null 가드, `RichEditorToolbar` 분리 시 `Target` 구독 해제·`PageMarginProperty` 구독·`_suppress` `try/finally`, RTF `\pict`/`\shppict`/`\shptxt`/`\pard`/`\sl` 목적지 가드 및 가로+세로 병합 `ApplyMerges` 그리드 투영.
  `AuditP0FixesTests` 15건 추가.
- **이슈 #114 호스트 API 3종 + HTML 공백 서식 수정**(2026-12-15, 미릴리스 — 다음 마이너 릴리스 대상):
  ① `RichEditor.SelectAll()` · `RichEditor.DeleteSelection()` 공개(`RichEditor.HostCommands.cs`, 기존 내부 헬퍼는 `DeleteSelectionCore()`로 분리).
  ② `RichEditor.HyperlinkClicked` (`HyperlinkClickedEventArgs`: `Uri`, `Handled`) 추가 — 좌클릭·우클릭 "링크 열기"·`OpenLinkAtCaretAsync()` 단일 경로(`ActivateLink`), 구독 시 우클릭 메뉴에서 커스텀 스킴(`entry:...`)도 활성화. `Alt+클릭`은 링크 안 캐럿 배치, `Shift+클릭`은 선택 확장(링크 실행 억제).
  ③ `Run.Tag` (`string?`) 추가 — 분할·병합(`RunFormatEquals`)·타이핑·Undo/Redo·내부 복사/붙여넣기·JSON/`.flow`(`"Tag"`, null 생략)·HTML(`data-are-tag`) 왕복에서 보존, `ClearFormatting()`과 포맷 페인터는 건드리지 않음. 함께 `HtmlDocumentFormatter.ParseInline`의 공백 전용 `#text` 노드가 감싸는 인라인 서식(배경·링크·`data-are-tag` 등)을 유지하도록 수정.
  `Issue114ApiTests` 16건 추가(반증 5건 빨강 확인), `PublicAPI.Unshipped.txt`·`docs/DOCUMENT_FORMAT.md`·`CHANGELOG.md` 갱신.
- **1.4.1 게시 완료**(2026-12-05, **#113 병합** `25927d8`): 고침만 — #110(빈 문단 서식)·#111(목록 켠 뒤 삽입 소실). 버전 1.4.1, CHANGELOG [1.4.1] 마감, PublicAPI 변화 없음.
- **게시 이력**: 0.9.0(07-12) → 1.0.0(07-31, API 동결) → 1.1.0(08-08) → 1.2.0/1.2.1(09-08) → 1.3.0(10-17) → 1.4.0(12-05) → 1.4.1(12-05, `25927d8`). 이후 미릴리스 병합: #115(이슈 #114 API 3종 + 전수조사 P0·P1·P2, `4a1f86e`) · #116(잔여 보안·성능·현지화, `541029f`). 다음 릴리스는 이슈 #114 공개 API 추가로 마이너(`1.5.0`) 대상.
- **목록 켜기 뒤 삽입이 문서 밖으로**(2026-12-05, 미릴리스, **#111 병합** `54d972b`, 포트 PR #97 병합): 구조 불변식 퍼즈 2000시드의
  6 실패(473·484·578·1193·1438·1735) 원인. 끌어 놓은(또는 클릭한) 인라인 표·그림이 선택된 채
  목록을 켜면 `SetListType`이 호스트 문단을 `SplitByNewlines` 사본으로 바꾸는데(객체는 같은 인스턴스로 옮겨감)
  `_selectedInlineTable`/`_selectedInline`은 버려진 호스트를 계속 가리킴 — 버려진 호스트의 `Inlines`에도 객체가 남아 있어
  `MoveCaretToInsertionPoint`의 `Contains` 검사를 통과, 다음 삽입(인라인 표·그림·구분선 등)이 문서 밖 문단에 들어가 사라짐(데이터 손실).
  수정: 분할 뒤 선택의 호스트를 객체의 새 `Parent`로 다시 지정. 단위 테스트 2(표·그림, 수정 빼면 2 빨강 + 6시드 빨강).
  WinUI 포트도 같은 경로로 재현(수정 전 2 빨강) → 같은 4줄, 포트 PR #97(`8206b6e`, 1219 통과). CI 두 레포 초록.

- **빈 문단 서식 소실**(2026-12-05, 미릴리스, **#110 병합** `0cf0011`, WinUI 이슈 #92·포트 PR #96 대조): 굵은 26pt 문단을
  Backspace·Delete·선택 삭제로 비운 뒤 치면 보통 10pt. 두 경로 모두 문단이 비면 서식 없는 `new Run`으로 채움 — 선택 삭제는
  `TextRange.DeleteInParagraph`, Backspace/Delete는 `RichEditor.DeleteLocalText`(포트와 달리 `TextRange`를 안 거치는 자체 순회).
  지운 첫 run을 빈 채로 남김(`TextRange.KeepEmptiedFormat`, 링크는 뗌, 그림만 지운 경우는 기존 채움) — 포트 조건과 같게.
  IME: 상류는 조합을 preedit 오버레이로만 그리고 모델은 확정(`OnTextInput`) 때 한 번 바뀌므로 포트의 "갱신마다 지우고 다시 넣기"
  결함 경로는 없음. 캐럿 Y 문제는 Win2D 고유라 대상 아님. `EmptiedParagraphFormatTests` 4(수정 빼면 4 빨강), unit **1592** ·
  render **93**, 형식 왕복 퍼즈 2000시드 통과. 구조 불변식 퍼즈 2000시드는 1994 통과·**6 실패(473·484·578·1193·1438·1735)** —
  main 소스에서도 같은 단계·같은 메시지라 기존 결함: `drop-move → toggle-bullet → insert-inline-table` 뒤 캐럿이 문서에 없는
  문단을 가리킴. → 위 항목(#111)에서 해결.

- **1.4.0 게시 준비**(2026-12-05, `fix/1.4-audit`): 외부 감사(안티그래비티, `v1.3.0..HEAD` 두 레포)의 주장을 재현으로 가림 —
  재현 4건(① 읽기 전용 포커스에서 깜박임 타이머 ② 셀→표 뒤 선택에 TSV를 붙이면 셀의 고르지 않은 글자 소실, 두 레포
  ③ 셀 안 빈 목록 항목 기호가 줄 간격만큼 위 ⑤ 글자+그림 셀 병합에서 다음 셀 글자가 그림 앞으로, 두 레포), 확인된 작은 것
  (`StartFormatPainter` 읽기 전용, cref 경고, 데모 여백 라벨, WinUI `DocumentChanged` 순서·AOT 경고·게시 게이트), 사용자 결정으로
  넣은 동작 변경 2건(⚠ `AllowRichPaste=false`는 그림·TSV도 평문, ⚠ `ToggleQuote` 섞인 선택은 모두 켬 — 둘 다 WinUI 규칙).
  과장·틀림으로 판정: SemiBold "데이터 손실"(에디터 경로로는 600 런이 안 생김), 링크 API가 `TextChanged`를 안 낸다(`PushUndo`가 냄),
  폭 맞춤에 `PageMarginProperty` 누락(있음). 이어서 처리: SemiBold(600 이상)를 `.json`·캐럿 서식·Ctrl+B 모두 굵게로(WinUI `IsBold`와 같게),
  HTML `HasBlockOrMedia` 메모(WinUI에서 이식), WinUI 빈 목록 항목 기호(최상위에서도 24pt 위 — 오프스크린 Win2D 렌더 테스트로 잡음).
  그대로 둠: 열거형 숫자 값 차이(`RichEditorShortcutId` Find 33↔31·SelectCell 31↔34·InsertLink 32↔33, `RichEditorIcon` Find 47↔48·
  PageMargin 48↔50 등 — 이미 게시라 1.x에선 못 바꿈, 두 컨트롤을 오가는 호스트는 숫자 말고 이름으로 쓸 것.). ⑤는 WinUI 기존 테스트(두 셀: 글자 한 줄 + 표 따라옴)가
  첫 수정을 막아 "블록이 딸려온 뒤의 셀은 그 뒤 문단"으로 고침. 반증: 수정 빼면 Avalonia 9건·WinUI 3건 빨강.
  unit **1588** · render **93**(로컬 Windows, Release), WinUI **1,204**. 버전 1.4.0·PublicAPI 이관·CHANGELOG [1.4.0] 마감.
  → #109로 병합, `v1.4.0` 태그·nuget.org·GitHub Release 게시 완료(2026-12-05). 새 README는 #108.
- **1.4.0 두 컨트롤 맞추기**(2026-12-03, `feat/1.4-parity`, 사용자 결정 = 범위 B): 외부 교차 검증 보고서를 코드로 대조한 뒤 진행.
  ① TSV: 새 표는 열 1,000 → 남은 칸만큼 행(포트 모양, 600×500이 600×416이던 것), 셀 채우기 행 추가도 칸 상한 안, 표 밖에서 걸친
  선택은 지우고 새 표. ② 셀 병합 한 줄 잇기 = 모든 셀이 한 문단일 때만(포트 조건). `TsvAndMergeParityTests` 6(수정 전
  4 빨강), 옛 동작 고정 1건 고침(`AuditFixTests` 병합). ③ 포트가 1.0부터 공개한 멤버를 같은 이름으로: 편집·클립보드·링크 명령 11개,
  `CanvasBackground`·`ShowCaretWhenReadOnly`, View 전달 3개, 툴바 3속성 StyledProperty화, `Paragraph.CloneFormat`·`TableBlock.Extract`.
  Ctrl+C/X는 `CopyAsync`/`CutAsync`를 부름. `HostApiParityTests` 12 · `CanvasBackgroundRenderTests` 1, 반증(캐럿·배경·툴바 3건 되돌리면 빨강).
  포트 쪽(같은 날, 포트 `feat/1.4-parity`): `IsDocumentEmpty` 이식, TSV 셀 채우기 S04/S06·S07·S11을 이쪽 규칙으로.
  구분선 "여백 → 왼쪽" 메뉴(포트 백로그)는 두 컨트롤 모두 지금 코드에 그 경로가 없음(여백 메뉴는 문단·그림·표만).
  데모 실기 확인(2026-12-04, 데모에 두 속성 체크박스 추가): 읽기 전용 캐럿(깜박임 없음·이동·블록 캐럿), 어두운 캔버스(연속 보기,
  쪽 보기는 용지가 덮음) 둘 다 정상.
- **목록 번호·기호 위치**(2026-12-02, 이슈 #104·#105, `fix/list-markers-104-105`): ① 번호 카운터가 하나뿐이라 중첩 목록의 첫
  하위 항목이 `b)`, 다음 상위가 `3.` → 수준별 카운터 `ListNumbering`(번호 항목 = 제 수준 +1·더 깊은 수준 초기화, 글머리표 = 제
  수준부터 초기화, 목록 아닌 블록 = 전부 초기화)을 렌더(최상위·셀·화면 밖 건너뜀)와 RTF 쓰기가 같이 씀. RTF 셀 안 번호가 전부
  `1.`이던 것도 함께. 동작 변화: 하위 글머리표가 바깥 번호를 끊지 않음. ② 기호를 줄 상자 맨 위에서 그려 줄 간격만큼 글자보다
  높았음(100% 4 px·200% 8 px, 신고자 측정과 같음) → 첫 줄 기준선(`LineBaseline`)에 맞춤, 빈 항목·셀 포함.
  `ListNumberingTests` 4건·`ListMarkerBaselineRenderTests` 8건, 반증: 각 수정 빼면 4건·6건 빨강.
  포트 대조(같은 날): 포트는 이미 수준별·기준선 맞춤이었고, 다른 2건(같은 수준 글머리표가 번호를 이어 줌, RTF 셀 안 번호가 전부 `1.`)을
  포트 PR #91로 맞춤. 수준 상한은 포트의 16으로 통일.
  빈 항목·셀 안 항목 테스트 추가(같은 날): 빈 항목은 첫 수정이 오히려 기호를 문단 위로 밀어 올렸다(빈 레이아웃엔 줄이 없어
  기준선 = 줄 맨 위) → 빈 런 서식의 글자 하나를 담은 복사본 레이아웃으로 잼(캐시 안 씀). 셀 테스트는 표 테두리 선을 지우고 비교.
  반증: 진짜 main 소스에서 셀 포함 6건 빨강, 빈 항목 수정만 빼면 2건 빨강(main에선 빈·찬 항목이 똑같이 높아 초록).
  unit **1562** · render **90** 그린(로컬 Windows).
- **`SavePdf` TTC 글꼴 수정**(2026-11-22, PR #101로 11-23 병합): TTC가 파일째 들어가고 뷰어가 0번 면으로 그리던 것 →
  FontName = PostScript 이름(ID 6)인 면이 하나면 그 면으로 추림, 못 정하면 그대로. 크기(바이트): 한글 세 문단 바탕 7,057,619 → 25,322 ·
  굴림 5,192,554 → 15,797. 설치된 48면 전부 자기 면을 찾고, Nirmala UI·Text의 굵게·세미라이트 4면이 자기 윤곽으로 바로잡힘.
  나머지 44면·비 TTC 358글꼴은 픽셀·추출 글자 동일(MuPDF·PDFium).
  ⚠ **추릴 때 `GDEF`·`GSUB`·`GPOS`·`cmap`은 넷을 같이 뺀다 — `cmap`을 되살리지 말 것**: HarfBuzz 8.3.1은 GDEF가 있으면 큰 CJK
  집합에서 실패(통째로 남음), 레이아웃 표만 빼면 `cmap`을 다시 싸다 접근 위반으로 **프로세스가 죽는다**(YaHei 서로 다른 9,971자
  문서의 `SavePdf`로 재현, catch 불가). 넷을 빼면 글꼴·글리프 집합 4,310조합에서 접근 위반 0, 실패 3(Cambria Math의 인위적 집합).
  추린 글꼴엔 비트맵 스트라이크가 없어 Windows 내장 PDF 엔진의 작은 배율에서 바탕·굴림이 윤곽으로 그려진다.
  `VectorPdfTests`에 10건, 수정 되돌리면 8건 빨강(2건은 대조군). unit **1558** · render **82** 그린(로컬 Windows, Release).
  3-OS CI 통과, render: Ubuntu·macOS 76(건너뜀 6), Windows 81(건너뜀 1).
- **`SavePdf` 글꼴이 거의 통째로 남던 것 수정**(2026-11-22, PR #99로 병합): ToUnicode `bfrange` 줄
  `<lo> <hi> <dst>`를 두 값씩 읽어 `<dst> <다음 줄 lo>`가 글리프 범위가 됐다 → 정규식이 줄 전체(배열 dst 포함)를 먹게.
  크기(바이트, `v1.3.0`의 추리기 코드는 수정 전과 같음): 한글 세 문단 6,959,570 → 28,772 · 30문단 7,403,671 → 238,984 ·
  영문 한 줄 55,662 → 8,930. 문서 8종에서 수정 전·후·안 추린 PDF의 픽셀과 추출 글자 동일(MuPDF·PDFium). 세 단위 이상 dst의
  `OverflowException`은 단위 테스트로만 재현(잰 문서엔 그런 줄 없음). 기존 테스트가 놓친 까닭: 그 문서는 `bfrange` 0줄.
  `VectorPdfTests`에 7건, 수정 되돌리면 6건 빨강(1건은 대조군). unit **1558** · render **72** 그린(로컬 Windows, Release).
- **`RichEditor.IsDocumentEmpty`**(2026-11-20, 이슈 #97, `feat/is-document-empty`): 호스트가 빈 문서일 때 자기 UI를 끄도록 바인딩용
  DirectProperty. 정의 = 글자 없는 문단만(표·그림·구분선·인라인 개체·공백은 내용). 요청은 `FlowDocument.IsEmpty`였으나 모델에 변경
  알림이 없어 `RichEditor`에 둠. 갱신: 편집은 `SetModified(true)`에서 게시(IsModified 보고와 같은 방식 — Render를 기다리지 않아
  그려지지 않은 편집기도 맞음), 문서 교체(undo/redo 포함)는 즉시. 이슈 답글에서 "다음 판에 넣음"이라 약속함.
  `IsDocumentEmptyTests` 9건, 반증: 편집 훅 빼면 3건·교체 훅 빼면 6건 빨강. unit **1558** 그린(로컬 Windows).
  **같은 이름으로 넣을 곳**: WinUIRichEditor 1.x.
- **셀 블록 복사의 행 높이**(2026-11-18, PR #95): `CellBlockAsTable`이 원래 표의 `RowHeights`가 블록 끝 행까지 닿지 않으면 정해진
  높이까지 통째로 버렸다 → 목록 밖 행은 0, 정해진 높이가 하나라도 있으면 씀(포트 `TableBlock.Extract`와 같은 규칙). 반증 있음.
- **스페인어 현지화**(2026-11-17, 외부 기여 PR #91 + #93·#94 용어 수정): 모든 키의 `es` 표, 내장 표마다 영어 표와 키가 같은지 검사하는 테스트.
  리뷰 수정: 글자 모양 명령 = "Formato de fuente"(글꼴 이름 칸과 같던 "Fuente"), 그림 개수 경고 앞 ⚠.
- **미릴리스**: 인라인 표 경계를 넘는 선택의 데이터 손실 수정(2026-10-18, 다음 판 = 1.3.1) — `CHANGELOG.md` `[Unreleased]`.
  포트(WinUIRichEditor) 게시 전 감사가 찾았다: 표 바로 뒤에서 Shift+← 한 번 → Delete가 표의 다른 셀을 전부 지움. 위치 순서를
  `PositionOrder`(인라인 표 안 = 호스트의 표 오프셋 k와 k+1 사이) 하나로 바꾸고 삭제·서식·텍스트·하이라이트·복사가 같은 구간
  (`TextRange.Covered`)을 쓴다. `SelectionPositionOrderTests`(무작위 선택 퍼즈: 복사 글자 = 삭제 글자) 20,000시드 불일치 0, 반증 6/6.
  화면 하이라이트는 자동 검증이 없다 — 포트 데모에서 같은 규칙을 사용자가 실기 확인(2026-10-18). 이 레포도 데모 실기 확인(2026-11-07): 셀 안 글자 단위 하이라이트, Delete는 칠해진 글자만.
  + 이슈 #75(2026-10-30): 줄바꿈된 하이퍼링크가 첫 줄에서만 링크로 동작 — `HitTestPoint`의 `IsInside`가 둘째 줄부터 false.
  링크 히트테스트를 줄별 텍스트 범위 검사(`IsOnText`)로 교체. 반증 테스트 있음, 데모 실기 확인(2026-10-30).
  + HTML 내보내기 보안 수정(2026-10-31): 글자의 `& < >`가 이스케이프 안 됨(`Entitize` 1인자 오버로드) → 글자 `<img onerror>`가
  살아있는 태그로 나감. 함께 셀 하나짜리 서식 런(`<td><b>x</b></td>`)이 HTML 읽기에서 서식을 잃던 것도 수정(`ParseInline`).
  호스트 앱의 표 HTML 왕복을 검토하다 발견. 반증 2/2. 포트 대조(2026-10-31): 이스케이프는 같은 결함 → 같은 수정(WinUIRichEditor PR #75), 셀 서식 런은 이미 맞음(`ParseInlineNode`).
  + 코드 리뷰 수정(2026-11-01, `src` 전체 리뷰): HTML 속성 엔티티 미해독(`href`의 `&amp;`가 왕복마다 불어남·Chrome
  `font-family: &quot;…&quot;`), HTML 이모지가 서로게이트 두 개로 나감·`&#128512;` 읽기 실패, RTF 머리글/바닥글의
  `\{ \} \\ \~ \'hh` 버림·`\_` 버림, 붙여넣기 await 뒤 문서 교체/읽기 전용 재확인 없음, 원격 그림 다운로드 상한 없음.
  SDK 없는 환경에서 작성 → 로컬 확인(2026-11-01): 빌드 0 warn · unit **1387** 그린. 붙여넣기 재확인·다운로드 상한은 자동 테스트 없음.
  + RTF 형광펜(`\highlight`)·링크(`HYPERLINK` 필드) 읽기/쓰기를 WinUI 포트에서 백포트. 보류: `ReplaceAll` O(일치×문단).
  로컬 확인에서 백포트 결함 2건 수정: 건너뛰는 목적지 안 필드의 `\fldrslt`가 본문으로 샘, 링크 주소의 `\uN`·`\\`를
  지시문 읽기가 버림(한글·역슬래시 주소 손실). 반증 3/3. 포트 대조(같은 날): 포트 main부터 같은 결함 2건 → 같은 수정을 포트 `fix/review-2026-11-01`에(포트 테스트 1071 그린, 반증 3/3).
  포트 대조(같은 날): 6번(RTF 형광펜·링크)을 뺀 전부가 포트에도 있어 같은 수정을 포트 `fix/review-2026-11-01`에 넣음.
  + 2차 리뷰 수정(2026-11-01, 다른 도구의 전수조사를 대조): 무변경 편집의 undo(Ctrl+X 빈 선택·대체 텍스트·링크 OK),
  재측정 누락(Ctrl+X·메뉴 잘라내기/삭제·`InsertHtml`·바꾸기·그림 교체), await 뒤 재확인(Ctrl+Shift+V·대화상자·그림 교체),
  바꾸기의 `\r\n`, HTML 색 브러시 Immutable, RTF `\uc` 건너뛰기의 줄바꿈. `ReviewFixes20261101bTests`. 로컬 확인(2026-11-02, 아래 실패 7건 처리 후 그린).
  + 3차 리뷰(2026-11-01, 두 레포 대조): HTML 그림 크기를 `border-width`·`line-height`·`max-width`에서 읽음, `font-size`의
  `em`/`rem`/`%`를 px로, 다른 `-color` 속성을 글자색으로(셋 다 포트도 같음 → 같은 수정). RTF 붙여넣기의 WMF/EMF 그림 → HTML 대체
  (포트에서 백포트). `RichEditorView`: 연속 보기에서 키마다 용지 폭 쪽 나눔(높이 캐시 thrash), 용지 변경·언어 변경에 상태 표시줄
  갱신. `ReviewFixes20261101cTests`. 오늘 바꾼 코드 재감사: 결함 없음. 로컬 확인(2026-11-02, 아래 실패 7건 처리 후 그린).
  + 정책(2026-11-01, 사용자 결정, `fix/policy-2026-11-01`): 그림·표 옆 Backspace/Delete = 선택 먼저, 링크 = 그냥 클릭(포트도 맞춤).
  + 파일별 전수조사 수정(2026-11-01, `fix/audit4-2026-11-01`, 정책 브랜치 위): RTF 리더 정렬·들여쓰기·글꼴표·기호·`\pn`·`\dibitmap`,
  그림 인라인/블록 표지(HTML·RTF), CSS 알파(`ColorUtil` 포트에서), h4–h6, JSON 열거값/점 없는 버전, 빈 undo 3종, 그림 끔이면
  붙여넣기 fetch 안 함, 드롭 파일 한도, 성능(위치 정렬·표 가로 이동 캐시·정규식·런 slice). `Audit4Tests`. 로컬 확인(2026-11-02, 아래 실패 7건 처리 후 그린).
  남김(보고만): 장식 헬퍼·`AppendHtml` 목록 중첩 중복, 선형 워크(P3, 측정 먼저).
  로컬 실행(2026-11-02) 실패 7건: 테스트 쪽 실수 3(문서 대입=수정됨, 버전 검사는 `DeserializeDocument`만), `\li` 읽기로 작성자 들여쓰기가
  돌아옴(포트와 같은 기대로 테스트 갱신), RTF의 비PNG/JPEG→PNG 재인코딩이 원본 바이트 보존 계약(`PictureTextOutputTests`)을 깸 → 철회(포트도).
  + **P7 측정 후 기각**(2026-11-02): 캐시가 버린 `TextLayout`(Avalonia 12에서 `IDisposable`)을 다음 렌더 끝에 해제해 봄 →
  4,000문단 창 스크롤 316쪽, 워밍업 뒤 해제 안 함 11.2 ms/쪽·1983 MB 할당·gen0 217 / 해제 10.9 ms/쪽·1958 MB·216 —
  잡음 수준(≈1%). "해제된 레이아웃을 읽으면 예외 없이 틀린 좌표" 위험을 질 가치가 없어 되돌림(커밋 5008d4c를 revert).
  다시 시도하지 말 것. 대신 보인 것: 스크롤 **쪽당 약 6 MB 할당**(어느 쪽이든) — 원인은 바로 아래 항목(해결).
- **열리는데 저장 안 되던 문서 수정**(2026-11-08, `SaveFailureFixesTests`): ① HTML 숫자 읽기가 `Infinity`·`NaN`·`1e400`·
  400자리 수를 받아 모델에 넣음 → 이후 모든 저장 `ArgumentException`(13경로 중 7경로 재현). `TryFinite` 한 곳으로, 단위 변환 결과까지.
  ② 표 중첩 약 12단 초과 저장 불가(JSON 기본 깊이 64) — HTML 판독기 최대 JSON 깊이 258(인라인 표)·RTF 32단 164를 실측해
  읽기·쓰기 `MaxDepth = 320`(블록 표 63단, 렌더 확인). 편집기로 64단 넘게 쌓은 표는 여전히 저장 불가(편집기에 중첩 한도 없음).
  ③ RTF `\sl-2147483648`이 `Math.Abs` 오버플로로 문서 전체를 빈 문서로. 반증 3/3(파일별 되돌림).
  + 합계 상한 2건(`InputTotalBoundsTests`, 반증 2/2): `.flow` 그림 합계 1 GB 넘으면 패키지 거부(그림 하나 256 MB는 그대로),
  HTML 붙여넣기 원격 그림은 앞의 서로 다른 주소 64개만 받음(전엔 전부 동시에, 하나당 256 MB까지).
  + 같은 브랜치(`fix/save-failures-2026-11-08`)에 결함 수정 백포트(2026-11-09, 포트 `fix/backport-1x-2026-11-09`에도 같은 수정):
  RTF 링크 `"`·스크립트 주소, HTML 글꼴 이름 속 `color:`, 줄 아래 클릭 +1, 정규화 빈 문단·RTF 빈 줄 = 빈 런 하나(두 컨트롤 JSON 통일),
  여러 문단 붙여넣기 한 규칙(`PasteSpliceRuleTests`), 쪽 보기 넘어간 개체 잔상·빈자리 클릭(`PageRoomClickTests`·`PageSliceRenderTests`),
  쪽 보기 크기 끌기 깜박임(`RowResizePageViewTests`), 빈 곳 표 그리기 미리보기(`TableDrawEmptyAreaTests`), 그림 클릭 화면 튐
  (`PictureClickScrollTests`). 모두 반증(수정 빼면 빨강). **실기 확인 필요**: 쪽 보기 세 항목, 셀 안 표 클릭 화면 튐(헤드리스 테스트 없음).
  + WinUI와 다르던 동작 맞춤(2026-11-09, 같은 브랜치): View 쪽 경계 끄지 않음, 읽기 전용 ReplaceNext, 흰 종이 자동 글자색(포트도),
  링크 모양, 줄 높이·줄 간격 상호 배타, 붙여넣기 %TEMP% 그림·`ms-clipboard-file:`, 굵게 600+, RTF 셀 `\par`=문단·행 정의 2회·셀 구분선
  안 씀, 툴바 지연 생성(포트는 피커만 — 대상 없는 툴바 생략은 포트 하네스 UI 스레드를 멈춰 뺌), 내보내기 PDF·가져오기 필터·빈 파일.
  + 선택·편집 규칙(2026-11-09, 같은 브랜치·포트 브랜치, 항목마다 커밋·반증, `SelectionEditRulesTests` 두 레포): 목록 토글 한 규칙
  (섞이면 켬, 끌 때 수준·마커도), 여러 문단 Tab=문단마다 들여쓰기·목록은 수준(포트는 목록 밖 Shift+Tab도), 셀 안 표·그림 "글자처럼
  취급"(인라인이 되는 그림은 줄 폭·240까지), 넣기는 선택을 안 지움(선택 끝·고른 개체 바로 뒤), 여러 줄 평문=줄마다 문단(캐럿 서식),
  인라인 표·셀 안 표 테두리=개체 선택(`_selectedInlineTable`), 셀 블록 잘라내기=표·온 행·온 열째, Delete는 비우기만, 개체 고른 채
  Ctrl 조합은 선택을 풂(Ctrl+Delete=개체 지움), 셀 블록이 걸친 병합 전체로 넓어짐. 옛 동작을 고정하던 테스트 고침: 메뉴 수렴 1(셀 안
  표에도 글자처럼 취급), `ViewerTableCopyTests` 6(테두리=개체 선택). **실기 확인 필요**: 인라인·셀 안 표 테두리 클릭의 파란 틀과
  그 뒤 키, 셀 블록 Ctrl+X, 여러 문단 Tab. 남은 차이: 블록 캐럿(최상위 표 테두리)은 그대로.
  + 편집·표 정합성 및 드래그 텍스트 이동/복사(2026-11-15, PR #92로 11-17 병합, `EditingAndTableImprovementsTests`): ① Undo/Redo 뒤 `_editRun` 초기화
  (Redo 직후 타이핑이 이전 단계에 합쳐져 Redo 상태가 유실되던 결함). ② 다중 문단 셀 병합 시 문단·블록 순서 보존, 병합/분할 뒤
  `InvalidateTableChain`·`InvalidateMeasure` 및 인라인 표 `ParagraphSig`/`BlockSig`에 병합(`ColSpans`/`RowSpans`)·세로 정렬 반영.
  ③ 한 셀 안 여러 문단 선택 복사(`CaptureBlockStructure`) 시 문단 구조·목록 서식 보존. ④ TSV 붙여넣기 빈 줄 제거, 표 셀 안 TSV
  붙여넣기 시 중첩 표 대신 기존 표 셀 채우기(행 자동 추가). ⑤ 표 중첩 32단 상한(`TableNesting`), 비유한(`NaN`/`Infinity`) 숫자 JSON
  직렬화 방어, HTML 글꼴 이름 `;` 제거. ⑥ `DeleteLocalText` 빈 런 불변식·인라인 개체 삭제 후 인접 런 병합·블록 삭제(`RemoveBlockToGap`)
  정합성·`CellBlockAsTable` 미지정 행 높이 생략. ⑦ 선택된 텍스트 마우스 드래그 이동/복사(`RichEditor.DragText.cs`, Ctrl=복사) 및
  표 그리기(`TableDrawRoom`) 본문 폭 상한. 모두 수정 전 빨강 확인.
- **프레임당 할당 = 문서 크기에 비례하던 것 수정**(2026-11-02, `perf/render-cull-text-2026-11-02`): 렌더 루프가 컬링 검사 **전에**
  모든 문단의 `BuildPlain`을 만들었다(4,000문단에서 프레임당 ≈6 MB, 끝까지 스크롤 ≈2 GB). 포트는 이미 목록 표지 경로에서만 만듦 →
  같게. `PerFrameAllocationTests`(1,000 대 4,000문단 프레임 할당 비교). 로컬 확인(2026-11-02): 전체 그린, 수정 되돌리면 새 테스트 빨강(반증).
- **중복 정리**(2026-11-02, `refactor/dedup-2026-11-02`): 장식 읽기/만들기 4+3벌 → `Documents/RunDecorations`, `AppendHtml`의 목록
  중첩 사본 → `ListNesting`(포트는 이미 공유, 장식은 포트 모델이 bool이라 해당 없음). 출력 불변 — 왕복 고정점·퍼즈로 확인.
  로컬 확인(2026-11-02): 전체 그린.
- **P3 대화형 경로의 문서 전체 탐색**(2026-11-02, `perf/p3-interaction-2026-11-02`): 측정 먼저 — 16,000문단에서 호버 10.8 ms,
  클릭 12.2 ms, 화살표 23.6 ms + 재측정 3.9 ms(1,000·4,000문단은 0.5~5 ms, 16,000에서 비선형으로 뜀). 측정 루프가 블록 시작 y를
  기록하고(`_blockStarts`) 좌표 탐색 5개는 이웃 3블록만, 블록 탐색 2개는 맵에서 바로. 사용 조건: 측정 유효·편집 대기 없음·같은 폭·
  같은 블록(아니면 예전 탐색). 포트는 이미 같은 맵(`EnsureBlockLayout`). 렌더·쪽 나눔 워크는 번호 누적 때문에 범위 밖.
  `BlockMapTests`(맵 유무 답 동일). 로컬 확인(2026-11-02): 전체 그린. 16,000문단 측정 후: 호버 1 µs, 클릭 6 µs, 화살표+재측정
  7.3 ms(그중 재측정 6.8 ms). 남은 것: 캐럿만 움직여도 NotifyStatus가 측정 전체를 무효화 — 편집 뒤 재측정 경로와 얽혀 따로 판단.
- **호스트용 링크 API**(2026-11-08, 외부 기여 PR #87 + 메인테이너 수정): `HasSelection`·`GetHyperlinkAt(Point)`·`SetHyperlink(string?)`·
  `TrySetHyperlinkAt(Point, string?)`. 호스트가 리플렉션 없이 자기 링크 UI를 만들게. 수정: 다른 서식 명령과 같은 모양(선택 없으면
  캐럿 단어), 셀 블록 선택도 선택, 점은 에디터 좌표 → `MapViewToDoc`(원안은 쪽 보기에서 빗나감), 클릭한 링크 변경이 선택을 지우지 않음.
  `HyperlinkApiTests`. 로컬 확인(2026-11-08): 빌드 0 warn · unit **1435** 그린, 좌표 변환 되돌리면 쪽 보기 2건 빨강(반증).
  포트에 같은 이름으로 추가(포트 PR #80). 이어서 주소 규칙을 포트와 맞춤(PR #89): 공백뿐이면 링크 제거, 그 밖엔 앞뒤 공백 제거
  (`NormalizeLinkUrl`, 되돌리면 3건 빨강).
- **1.3.0에 넣은 데이터 손실 수정**(2026-10-15, 사용자 결정): 범위 밖 숫자(`1e400`) 읽기 거부, 인라인 표를 담은 제목·문단의
  HTML 서식 손실, 표를 건넌 복사가 끝 문단을 통째로 가져오던 것. `DataLossFixesTests`·`DataLossFixesEditorTests`, 모두 수정 전 빨강 확인.
- **검증**: unit **1558** · render **82** 그린(2026-11-23, `59ad8f9`(#101의 head), 로컬 Windows Release) ·
  3-OS CI는 각 PR에서.
- **레이아웃 캐시 = 화면에 있는 것만** (2026-09-30): 측정·페이지 나눔·지나가는 워크는 높이 캐시를 읽고, 렌더 뒤 LRU 256개로 트림.
  8,000문단 270 → 39 MB. 대가: 다시 화면에 들어온 문단은 재셰이핑(2,000문단 스크롤 +4 ms/쪽). 퍼즈에 **높이 오라클**
  (편집한 편집기 = 새 편집기 측정 높이)이 생겨 목록 토글 측정 누락·서명 해시 상쇄를 잡았다. 포트 대조(2026-11-08): 서명 상쇄는
  포트에도 있어(28쌍 중 2쌍) 같은 `Avalanche`로 수정, 목록 토글은 포트에 없음(`AfterFormat`이 매번 재배치) — 포트 `LayoutCacheBackportTests`.
- **의존성**: Avalonia **12.1** 이상(12.0.x는 Shift+Enter 2회로 `TextLayout` 무한 루프 — 엔진 버그라 상향이 유일한 수정).

**기능 (전부 동작·테스트 그린)**
- 인라인 서식(굵게/기울임/밑줄/취소선·글꼴·크기·색·형광펜·하이퍼링크), 문단(정렬·줄간격(HWP식 %)·들여쓰기·제목·목록·인용)
- **표**: 병합, 열/행 리사이즈, Tab 내비, 셀=블록 컨테이너(다중 문단·그림·구분선·**중첩 표**), **인라인 표**(HWP식 글자처럼),
  드래그 크기 지정 삽입, 셀 세로 정렬, F5 셀 블록 선택, 표·그림 끌어 옮기기(Ctrl=복사), 행·열 공개 API
- **그림**: 블록/인라인, 모서리·가로·세로 손잡이, 교체·저장, 대체 텍스트, 표시 크기 디코드
- 찾기/바꾸기(찾기 막대·Ctrl+F/H·F3), undo/redo(64MB 예산), 우클릭 메뉴(HWP식), Word 표준 단축키
- 클립보드(내부 리치·CF_HTML·외부 HTML/RTF·이미지·Excel/TSV→표), **HTML/JSON/RTF/.flow** 입출력
- CJK **IME**, 페이지 보기(용지·방향·**여백 네 변**·머리글/바닥글/쪽번호), 인쇄, **벡터 PDF**(Skia + HarfBuzz 글꼴 추리기, 불가 시 래스터)
- 드롭인 `RichEditorView`(에디터+툴바+찾기 막대+상태바), `ToolbarLevel`, `IsReadOnly`+`Allow*`, 현지화(ko/en/es),
  호스트가 읽는 **단축키 표**(`RichEditorShortcuts`)

**완료된 마일스톤**: Phase 1~6 · P(페이지/인쇄) · N0~N6(NuGet) · A(셀 안 블록) · B(인라인 표) · G1(기하 워커 통합) ·
G2(문단 순회 워커 재귀화) · 1.0 준비 P1~P5(상호작용 테스트 인프라 · 렌더 픽셀 · 상호운용 · 성능 실측 · API 리뷰).

---

## 🎯 남은 일

**0. 지금 열린 것 (2026-12-19)**
- **전수조사(라운드 37)의 남은 것**(2026-12-23): 결정할 것 7가지(7절)와 눈·실기로 볼 것(위 "처리 현황")은 [`docs/audit-2026-12-23.md`](docs/audit-2026-12-23.md). 포트(WinUIRichEditor) 대조는 아직 — 화면을 뺀 코드 결함은 대부분 같은 뿌리일 수 있다.
- **다음 릴리스(1.5.0) 시점**: `[Unreleased]`에 12-17~12-19 고침이 쌓였다(두 레포). 낼지·언제는 사용자 결정.
- **할 일(감사 후속 중기 리팩토링 잔여)**: `RichEditor` 상호작용 상태 분리는 포인터 제스처까지 끝(2026-12-17, 위 현재 상태). 테스트 `BindingFlags.NonPublic`→`internal` 전환은 끝(2026-12-17, 위 현재 상태). (`RtfDocumentFormatter`/`HtmlDocumentFormatter` Writer 분할·`InteractionHost` 자동 정리는 P2에서 완료.)

**1. 1.3.0 게시 — 끝(2026-10-17)**: PR #72 머지 → `v1.3.0` 태그(`7d76812`) → 3-OS CI + Trusted Publishing 게시 성공 →
nuget.org 공개(약 4분 뒤), 패키지 페이지 육안 확인(README 그림 3장·링크 정상). 게시 절차는 그대로: `<Version>` → Unshipped를 Shipped로 →
CHANGELOG `[Unreleased]` → 버전 → PR로 3-OS CI → `v*` 태그 push → 패키지 페이지 확인.

**1f. 1.3.0 마지막 감사 (2026-10-17)** — 사용자가 고른 범위: `src` 전체(약 21,700줄) 다시 읽기. 결함 **7건**, 전부 빨강 먼저 →
수정 → 수정을 되돌려 빨강 확인. 테스트: `Release13AuditTests`·`Release13RenderAuditTests`. 경과는 CHANGELOG.
- 크래시 2: 문서가 말하는 크기의 **합**이 무한대(JSON 1e308 두 개, 붙여넣은 HTML `width="Infinity"`) → Avalonia 측정 예외 ·
  BMP 헤더 `int.MinValue` → 그림 크기 메뉴에서 `OverflowException`.
- 데이터 손실 1: 줄 안 글자에서 **그 줄의** 인라인 표 셀까지 선택 후 삭제 → 표와 줄 나머지 삭제(라운드35는 윗줄에서 들어오는 경우만 고침).
- 멈춤·메모리 3: 셀 1만 개 넘는 표 = 레이아웃 캐시 prune이 매 빌드마다 문서 전체 순회(2만 셀 77 s → 1.3 s) · TSV 붙여넣기에
  가져오기 표 상한 누락(4.5 KB → 451,500셀) · `.flow` document.json 압축 해제 무제한(379 KB → 1.9 GB).
- 조작 1: 인라인 표 셀 안 중첩 표에서 ←/→가 가장자리에서 멈춤.
- **사용자 결정(10-17)**: `.flow` document.json 상한 **256 MB**(그림 항목과 같은 값) · 접근성 `SetValue`는 기록만(아래 알려진 제한).
- PR #67(호스트 모델 편집)에서 실측한 빈 undo 단계(목록 접두사 뒤 `InsertText(" ")` — 체크포인트 두 번)는 그 브랜치에서 고침
  (사용자 결정). 뿌리가 같은 키보드 경로(캐럿이 접두사를 떠났다 돌아온 뒤의 공백)도 함께 고쳐졌다.
- 기각(실측): Avalonia `OpenWriteAsync`가 기존 파일을 자르지 않아 내보내기가 꼬리를 남긴다는 의심 — 자른다(100 B → 3 B) ·
  `<col width="Infinity">`·`line-height:1e308%`는 높이가 무한대에 닿지 않음 · PR #68(보기 모드)은 읽어서 결함 없음.
- 교훈: 이번에도 공허한 초록 3번 — 새 `RichEditor`는 `Document`가 null이라 `InsertHtml`이 그냥 반환, 첫 렌더가 스톱워치
  시작 전(`InteractionHost.Create`)에 일어남, 창에 직접 넣은 편집기는 무한 높이 측정을 받지 않음(실제 호스트는 ScrollViewer).

**1e. 보기 모드 (2026-10-17)** — `RichEditor.ViewMode`(기본 `Continuous`): 맨 컨트롤은 어떤 문서든 연속으로 그리고, 쪽은
`ViewMode = Page`에서만(`RichEditorView`는 `Page`로 연다). 용지 설정은 문서 것으로 보존·저장·인쇄. 툴바의 용지·방향·여백 칸은
쪽 보기일 때만. ⚠ 맨 컨트롤에 `PageSize`로 쪽을 보이던 호스트는 `ViewMode = Page`를 더한다. 사용자 결정(10-17): 1.3에 넣음.
"열린 문서와 같은 값의 호스트 쪽 설정을 기록 못 함" 빈틈은 넣지 않았다(별개 결함, 미측정).
WinUI 1.x는 별도로 정한다.

**1d. 호스트가 문서를 직접 고치는 경로 (2026-10-17)** — 외부 평가가 짚은 "모델 불변식이 컨트롤 편집 경로에만 있다"를
측정했다. 모델은 변경 알림이 없다(`Paragraph.Inlines`·`TableCell.Blocks`는 `List`, `Run.Text`는 자동 속성, 지워진 요소의
`Parent`도 그대로). 호스트가 직접 고치면: 캐럿 문단 제거 후 타이핑이 **사라짐**, 추가한 문단에서 Enter가 줄바꿈(부모 미연결),
끝에 추가한 표 뒤에 문단이 없음. `Run.Text` 변경 후 재측정은 원래 맞았다. 같은 문서 재대입은 무시, `null` 경유는 undo가 지워져 우회로도 없었다.
수정: 공개 `NotifyDocumentChanged()`(Unshipped 추가 — 재연결·정규화·캐시 비움·떨어져 나간 캐럿은 문서 끝, undo 유지, 묶기 끊기).
사용자 결정(10-17): 셋(공개 메서드 / `CollectionChanged` 자동 감지 / 방어만) 중 **공개 메서드** — 편집 경로에 비용이 없고, 자동 감지는
`List`라서 최상위 `Blocks`만 볼 수 있다. 측정 중 함께 나온 **공개 `InsertText`가 undo 체크포인트를 안 남기던 결함**도 같이 고침
(내부 호출부 5곳은 전부 먼저 남기고 있어 private `TypeText`로 분리). 테스트 `HostModelMutationTests`, 세 수정 각각 반증.
포트(WinUIRichEditor)도 같은 이름으로 들어와 있다(포트 `HostModelMutationTests`, 2026-11-08 확인).

**끝난 항목** — 포크 기여(1c, 10-11) · JSON 경량화·형식 일치화(1b, 10-01) · 라운드35 전수 감사(1a, 10-01) · 라운드34 미테스트 파일 감사(2, 09-23) · 포트 대조(3, 09-24)의 경과·결정·기각 목록은 아카이브 [`docs/roadmap-archive.md`](docs/roadmap-archive.md) "1.3.0 준비 작업 로그"로 옮겼다. 포트 대조: 라운드35는 포트 PR #62(2026-10-01, 20건 중 14건 백포트), 레이아웃 캐시는 위 "레이아웃 캐시" 항목(2026-11-08).

**알려진 제한 (의도적으로 둠)**
- 접근성 `ValuePattern.SetValue`(화면 낭독기·받아쓰기 도구)는 `LoadHtml`을 탄다 — undo 기록이 지워지고 `IsModified`가 false가 된다
  (1.3.0 감사, 사용자 결정 10-17: 기록만).
- RTF는 비대칭: 인라인 표·대체 텍스트는 RTF 자리가 없음(인라인 표는 `{\*\arinline}`로 자체 왕복만 복원).
- ~~붙여넣기 배선은 헤드리스에 클립보드가 없어 테스트 밖~~ — **틀린 기록이었다**(라운드34): 헤드리스 `TopLevel.Clipboard`가
  `SetTextAsync`/`SetDataAsync`로 왕복하고 `PasteFromClipboardAsync`를 끝까지 태운다(`ClipboardAuditTests`). 세 경로 배선 테스트는 이제 쓸 수 있다.
- mac/Linux는 best-effort(3-OS CI 그린, 실기 동작은 리포트 주도).

---

## 📐 아직 유효한 결정

| 결정 | 날짜 |
|---|---|
| 손상 파일(JSON/`.flow`/`document.json` 없는 zip)은 **예외** — 빈 문서로 읽지 않는다(호스트가 원본을 덮어쓰게 됨) | 07-31, 09-12 |
| 상호운용 검증은 **리포트 주도** — 선제 전수 파기 중단. 재현 도구는 [`tools/rtfgen/`](tools/rtfgen/README.md)(Word COM 읽기 전용 하네스, HWP는 자동화 불가 → 사람) | 08-08 |
| 줄 간격 = **글자 크기 × HWP 비율**, 기본 160%, 문단 아래 여백 기본 0(그림·표는 10). 포트도 동일 | 09-15~16 |
| 표를 통째로 잡은 상태(전체 선택·블록 캐럿)의 Delete/잘라내기 = **표 삭제**. 일부 셀 블록은 셀만 비움 | 09-13 |
| 셀 블록 = 선택 두 끝에서 파생(모드 플래그 없음). 한 셀 블록은 `_cellBlockMark`. 포트와 통일 | 09-13 |
| 제목 적용 시 run 크기: **여기는 본문 기본값으로 초기화**, 포트는 직접 지정 크기 유지 — 알려진 분기 | 09-12 |
| 편집 중 링크 클릭: **여기는 일반 클릭으로 연다**, 포트는 Ctrl+클릭 — 알려진 분기(사용자 결정, 유지) | 09-23 |
| 붙여넣은/읽은 HTML의 스크립트 링크(`javascript:`·`vbscript:`·`data:`)는 읽을 때 버린다(글자는 남김). 네트워크 공유 `file://` 그림은 설정과 무관하게 안 읽는다 | 09-23 |
| WinUI의 "게이트 추출"(순수 함수화)은 백포트하지 않는다 — 여기는 `InteractionHost`로 실입력 구동이 이미 가능 | 08-06 |
| CI 퍼즈 시드는 20(병합 결함을 8/20이 잡음), 큰 시드(5000)는 손으로 | 09-07 |
| 벡터 PDF는 Skia PDF(여러 OS). 포트는 별도로 Windows "Print to PDF" 경로 | 09-12 |

---

## 🧠 누적 교훈 (반복해서 확인된 것만)

- **자체 왕복은 writer·reader가 공유하는 방언을 못 본다.** Word/HWP/브라우저 측정만이 잡았다(RTF 테두리 없음, `\clmgf` 병합, 용지).
  육안보다 측정 — 브라우저 `getBoundingClientRect`, Word 객체 모델.
- **포매터는 전부 붙여넣기로 닿는 신뢰 불가 입력이다.** 정상 왕복 말고 깨진·악성 입력을 넣을 것. 누적형 결함은 **반복 왕복(고정점)**으로만 보인다.
  **값만이 아니라 크기와 깊이도 입력이다**(라운드35): 재귀 깊이(스택 오버플로는 catch 불가 = 호스트 종료), 패딩·증폭(행 × 최대 열),
  헤더가 주장하는 픽셀 수. 헤드리스 단위 테스트의 `Bitmap`은 디코드하지 않는 가짜라 메모리 측정은 반드시 real Skia(Tests.Render)에서.
- **생성 쪽이 만들지 않는 형태는 조용히 0% 커버다.** 불변식을 늘리는 것과 그 불변식이 실행되게 하는 것은 다른 일(퍼즈에 병합이 없었다).
- **반증(수정을 되돌려 테스트가 빨개지는지)을 매번 한다.** 폴백이 "틀린 이유로 맞는 답"을 주는 공허한 테스트가 여러 번 잡혔다.
  라운드34에서도 셋: 캐럿 없는 편집기(문단 명령이 조기 반환), 착지점이 인라인 표를 빗나간 ↓, 투명 배경을 흰색으로 가정한 픽셀 판정.
  **"그 경우를 실제로 탔다"는 전제 단정**(예: 캐럿이 인라인 표 안에 떨어졌는지)을 테스트에 넣어 둘 것.
- **명령 × 상태 행렬은 목록으로 읽어선 안 보이는 것을 센다.** `PushUndo` 호출 76곳을 읽어서는 빈 Undo 단계를 못 찾았고, 행렬이 90건을 한 번에 냈다(2026-12-18).
  결과의 절반은 하네스 산물이었다(같은 글자로 바꾸는 타이핑, JSON에 없는 `Run.Tag`, 사용자가 만들 수 없는 선택 상태) — 건마다 최소 재현으로 확인한 뒤에만 결함으로 센다.
  헤드리스 글리프 폭은 스텁이라 "두 오프셋이 한 자리" 같은 기하 결과는 real Skia에서 다시 잴 것.
- **새 축을 열 땐 하네스부터 의심하라.** 안 끝나는/죽는 테스트는 재실행 말고 **프로세스를 소유해서 계측**(콘솔 앱 + `dotnet-stack`).
- `InvalidateMeasure` 누락 주장 전 체인 확인: `ResetCaretBlink()`→`NotifyStatus()`→`InvalidateMeasure()`, `PushUndo()`는 레이아웃 캐시를 버린다
  (외부 감사 8건 오진의 원인).
- 프로세스 전역 브러시/펜(정적 필드·속성 기본값)은 `Immutable*` — 스레드 귀속 크래시. 전역 스캔 테스트가 지킨다.
- **렌더 테스트에서 채널을 이름으로 짚지 말 것.** `CopyPixels`는 백엔드의 배치를 준다 — Skia는 Windows·Linux가 BGRA, macOS가 RGBA다.
  채널끼리 비교(`max-min`)하거나 알파(두 배치 모두 인덱스 3)를 쓴다. 라운드33에서 이 가정 하나가 macOS CI를 이틀 빨갛게 만들었다.
- **헤드리스 테스트 함정**: 그림 디코드가 필요하면 `[AvaloniaFact]`(아니면 그림이 조용히 안 들어옴) · 내부 클립보드는 static(복사 전 비울 것) ·
  메뉴 Click만 일으키면 메뉴가 열린 채 남음 · 임포터는 64px 미만을 인라인으로 · 반증 복원을 `Copy-Item`으로 하면 옛 수정 시각 → 증분 빌드가 교란 DLL 사용.
- **반증용 임시 수정을 PowerShell `Get-Content`/`Set-Content`로 하지 말 것.** 5.1의 왕복이 소스를 ANSI로 읽어 비ASCII(주석의 —)를 깨뜨리고
  `-Encoding utf8`은 BOM을 붙인다 — 교란은 되돌렸는데 파일은 안 돌아온다. 편집 도구로 넣고 빼거나 `git checkout -- <file>`로 되돌릴 것.
- 게시 후 nuget.org 패키지 페이지를 눈으로 본다 — README raw HTML이 태그 그대로 찍힌 걸 5주간 몰랐다(1.2.1).

---

## 🔵 백로그 (착수 미정)

- **문서 암호화(`.flow`)** — 설계 완료(07-31): 매직 헤더 + AES-256-GCM + PBKDF2-SHA256 600k, 암호화 파일은 zip이 아니게.
  무의존성(PBKDF2 600k = 124ms). **미결**: Argon2id용 의존성 1개 수용 여부.
- 단락 경계 넘는 Find(줄바꿈 포함 검색어만, 실사용 극저) · HWP/XLS(구) 붙여넣기 · blockquote/중첩 목록 깊이 정밀화
- 인라인 객체 공통 추상(`InlineObject`) — 세 번째 인라인 타입이 실제로 생기면
- **2.0 후보: 모델이 자기 불변식을 지키기** — `Paragraph.Inlines`·`TableCell.Blocks`를 알림 컬렉션으로, 넣을 때 `Parent` 연결·뺄 때 해제,
  문서가 변경 이벤트 하나를 올림 → 편집기는 그것만 듣는다. 공개 타입 변경이라 1.x 불가(10-17 결정). 그때 `NotifyDocumentChanged`는 호환용으로 남는다.
- 의도적 보류(측정상 저가치): 델타 Undo · `ComputePageBreaks` 캐시 · HTML `HasBlockOrMedia` O(n²) · `ReplaceAll` O(N²) · G1 P2(BlockBox 캐싱)
  · **`GetStatus` 캐럿 이동마다 전체 순회**(10-17 실측, Release 헤드리스): 글자 100만 개당 약 3 ms 선형 — 8,000문단(68만 자) 2.4 ms,
  32,000문단(274만 자) 8.8 ms(같은 문서 재측정 11.2 ms와 합쳐 프레임 초과 가능). `RichEditorView` 상태바만 부른다(`SelectionChanged`).
  고친다면 상태바 갱신을 `Dispatcher` Background로 합치기(공개 API 변화 없음).

---

## 📌 작업 규칙

- 진행 상황·보류 항목은 **이 파일**을 먼저 확인하고, 작업 후 갱신한다. 라운드 경과는 끝나면 아카이브로.
- 각 단계는 독립 출하 + 테스트 그린 유지. GUI 경로(포인터·포커스·키 조합)는 데모 실기 확인 — 라운드3 결함 24건 중 11건이 여기서만 나왔다.
- 비자명한 엔진 규칙은 [`CLAUDE.md`](CLAUDE.md) "비자명한 핵심 규칙" 참조.
