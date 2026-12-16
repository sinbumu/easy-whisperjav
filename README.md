# easy-whisperjav

WhisperJAV로 음성을 인식하고 로컬 Ollama로 자막을 번역하는 Windows용 WPF 유틸리티입니다. 탐색기에서 파일이나 폴더를 놓으면 작업 큐에서 한 파일씩 처리합니다.

> 스크린샷 자리 · 첫 릴리스에 작업 큐와 환경 설정 화면을 추가합니다.

## 사전 요구사항

**이 앱은 WhisperJAV와 Ollama를 대신 설치하지 않습니다. 먼저 로컬 환경을 구성하세요.**

- Windows 10 또는 11 x64.
- 동작하는 [WhisperJAV](https://github.com/meizhong986/WhisperJAV) CLI. v1.10.4 기준입니다. venv의 `Scripts`에 `whisperjav.exe`와 `whisperjav-translate.exe`가 있어야 합니다.
- WhisperJAV가 사용하는 Python, FFmpeg, 그리고 GPU 사용 시 해당 가속 환경.
- 실행 중인 [Ollama](https://ollama.com/)와 적합한 설치 모델. 번역 요청은 로컬 주소로만 전송됩니다. 기본 주소는 `http://localhost:11434`입니다.
- 소스에서 빌드하는 경우 .NET 8 이상 SDK와 .NET 8 Windows Desktop Runtime. 아래의 자체 포함 EXE는 .NET 런타임을 포함합니다.

## 사용 방법

1. 일반 사용자 권한으로 앱을 열고 **환경 및 출력**에서 WhisperJAV 경로를 입력하거나 **WhisperJAV 자동 감지**를 누릅니다. 자동 감지는 `WHISPERJAV_HOME`, PATH와 일반적인 설치 폴더를 확인합니다. 수동 선택은 실행 파일, venv `Scripts` 폴더, 설치 루트를 지원합니다.
2. **연결 테스트**로 CLI와 Ollama를 확인합니다. 설치 모델을 선택하고 필요하면 언어, ASR 모드, 배치 크기, 컨텍스트, 최대 출력 토큰, 온도와 Thinking 설정을 조정합니다. 기본값은 일본어 → 한국어, qwen / anime-whisper, 배치 18개, 컨텍스트 12,288, 최대 출력 2,600, 온도 0.3, `think: false`입니다.
3. 탐색기에서 미디어나 폴더를 놓거나 **파일 추가** / **폴더 추가**를 사용합니다. 지원 확장자는 WAV, MP3, FLAC, M4A, OGG, MP4, MKV, AVI, WEBM입니다. **하위 폴더 검색**을 켜면 폴더를 재귀적으로 읽습니다.
4. **작업 시작**을 누릅니다. 진행률과 로그에서 상태를 보고, 필요하면 **현재 작업 중단**으로 현재 작업을 취소하고 큐를 일시 정지합니다. **실패 항목 재시도**는 실패한 파일만 처리합니다.

완료된 큐 항목을 더블클릭하면 원본 폴더가 열립니다. 행을 우클릭하면 목록에서 제거하거나, 원본 폴더를 열거나, 생성한 자막을 삭제할 수 있습니다. 삭제 전에 대상 경로를 확인할 수 있습니다.

**작업 히스토리**에는 앱에서 완료한 작업이 저장됩니다. 기록을 더블클릭하거나 자막 폴더 열기를 선택하면 출력 폴더가 열립니다. 개별 기록 삭제는 실제 파일에 영향을 주지 않습니다. 기록은 실행 위치와 관계없이 `%LocalAppData%/easy-whisperjav/history`에 저장됩니다. 앱을 시작하면 현재 EXE 옆의 이전 히스토리도 병합합니다. 이전 기록이 다른 폴더에 남아 있다면 그 폴더에서 새 EXE를 한 번 실행해 가져올 수 있습니다.

작업 큐와 작업 히스토리의 **소요 시간**은 파일 처리 시작부터 종료까지 잰 시간입니다. 큐 대기 시간은 제외되며, 이전 버전에서 저장한 기록은 `—`로 표시됩니다.

### 영상에 입혀진 자막 번역

영상 파일은 한 번 실행하면 일본어 음성을 인식하고 화면의 일본어 글자를 OCR로 읽습니다. 두 번역을 같은 이름의 `.ass`에 저장합니다. 화면 번역은 원문 바로 위에 두고, 동시에 나오는 음성 자막이 원문이나 화면 번역과 겹치면 음성 자막을 위로 옮깁니다. 화면 최상단 글자는 공간이 충분하면 원문 아래에 번역을 배치합니다. 화면이 가득 찬 경우 앱이 로그에 표시합니다.

기본 OCR 범위는 전체 화면입니다. 하단 등 특정 부분만 읽으려면 큐에서 영상을 선택하고 **영상 OCR 영역 지정**을 누릅니다. 일본어 글자가 보이는 시간(초)을 입력하고 **프레임 보기**에서 영역을 드래그하세요. OCR은 초당 4프레임으로 샘플링합니다. **원본 언어 SRT 보관**을 켜면 음성 원문은 `.asr.ja.srt`, 화면 원문은 `.ocr.ja.srt`로 따로 저장됩니다. ASS를 지원하는 플레이어에서 영상과 ASS 자막을 함께 여세요. 음성 파일은 계속 `.srt`로 출력합니다.

OCR은 텍스트 탐지와 인식에 [PP-OCRv5 모바일 모델](https://www.paddleocr.ai/v3.3.0/en/version3.x/algorithm/PP-OCRv5/PP-OCRv5.html)을 사용하며, CPU에서는 oneDNN 가속을 먼저 시도합니다. [VideOCR의 프레임 선별 방식](https://github.com/timminator/VideOCR#tips)을 바탕으로 OpenCV에서 비슷한 프레임을 먼저 걸러냅니다. 건너뛴 프레임에는 직전 OCR 결과와 글자 위치를 재사용합니다. 화면 변화가 많으면 OCR 횟수도 늘어나므로 글자가 일정한 위치에 나오는 영상은 영역을 지정하는 편이 빠릅니다.

영상 통합 모드는 WhisperJAV, FFmpeg 및 FFprobe와 PaddleOCR 3.3.2, PaddlePaddle 3.2.2가 설치된 Python 3.11을 사용합니다. 아래 경로에 환경을 만들거나, 설치된 환경의 `python.exe`를 **환경 및 출력 → OCR Python 경로**에서 지정합니다. 첫 OCR 실행에서 공식 모바일 모델을 내려받습니다.

```powershell
$ocrRoot = Join-Path $env:LocalAppData 'easy-whisperjav\ocr'
uv venv --python 3.11 (Join-Path $ocrRoot '.venv')
uv pip install --python (Join-Path $ocrRoot '.venv\Scripts\python.exe') paddleocr==3.3.2 paddlepaddle==3.2.2
```

### NVIDIA GPU로 영상 OCR 실행

Windows x64의 RTX 5090에서는 아래와 같이 별도 Python 3.11 환경에 CUDA 12.9용 PaddlePaddle을 설치할 수 있습니다. 앱은 `.venv-gpu`를 발견하면 OCR에 먼저 사용합니다. GPU 환경이 없으면 CPU에서 실행하고, GPU 작업이 실패하면 해당 영상의 OCR을 CPU에서 처음부터 다시 실행합니다. CPU 재시도에는 **환경 및 출력 → OCR Python 경로** 또는 기본 `.venv`가 사용됩니다.

```powershell
$ocrRoot = Join-Path $env:LocalAppData 'easy-whisperjav\ocr'
$gpuEnv = Join-Path $ocrRoot '.venv-gpu'
$gpuWheel = 'https://paddle-whl.cdn.bcebos.com/stable/cu129/paddlepaddle-gpu/paddlepaddle_gpu-3.2.2-cp311-cp311-win_amd64.whl'
uv venv --python 3.11 $gpuEnv
uv pip install --python (Join-Path $gpuEnv 'Scripts\python.exe') paddleocr==3.3.2 paddlex==3.3.13 $gpuWheel
```

첫 설치에는 GPU 런타임 패키지 다운로드가 포함됩니다. OCR 로그의 `(CUDA)`와 GPU 이름으로 가속 경로를 확인할 수 있습니다. [PaddlePaddle GPU 설치 문서](https://www.paddleocr.ai/latest/en/version3.x/paddlepaddle_installation.html)

### 설정과 출력

- 기본 출력은 원본 옆의 같은 이름으로 저장됩니다. 음성은 `.srt`, 영상은 `.ass`를 사용합니다. 별도 출력 폴더와 **추가한 폴더 구조 유지**를 함께 쓰면 추가한 최상위 폴더 이름과 그 아래 상대 경로를 유지합니다. 출력이 겹치는 대기 항목은 경고합니다.
- 기존 최종 자막 건너뛰기와 원본 언어 SRT 보관이 기본으로 켜져 있습니다. 음성 파일의 일본어 원본은 `.ja.srt`로 저장되며, LRC는 선택 사항입니다.
- UTF-8과 타임스탬프는 항상 검증합니다. 품질 검사 옵션은 태그와 대상 언어에 맞지 않는 문자 누출을 확인합니다. 한국어 대상은 한자·가나·로마자도 검사합니다. 자연스러움과 말투는 지침과 배치 경계의 문맥에 의존합니다.
- 앱은 WhisperJAV ASR이 종료된 뒤 Ollama 네이티브 `/api/chat`을 호출합니다. Thinking을 끄면 모든 요청에 `think: false`를 사용합니다. 자막 배치의 앞뒤 문맥을 전달하고 검증을 통과한 결과만 저장합니다.
- 지침 경로가 비어 있으면 대상 언어에 맞는 내장 지침을 씁니다. 일반 텍스트 및 WhisperJAV의 `### prompt`, `### instructions`, `### retry_instructions` 형식 파일을 지원합니다. **기본 템플릿**으로 편집을 시작할 수 있습니다.
- 설정과 기본 지침은 실행 파일 옆 `config.json`, `prompts/`에 저장합니다. 쓰기 어려운 위치에서는 `%LocalAppData%\easy-whisperjav`를 사용합니다. 탐색기 드롭은 앱과 탐색기가 모두 일반 권한일 때 사용할 수 있습니다.

## AI 코딩 에이전트(Codex / Claude Code / Antigravity)에게 WhisperJAV + Ollama 세팅 시키는 프롬프트

아래 블록을 복사해 본인의 Windows PC에서 실행할 AI 코딩 에이전트에 붙여 넣으세요.

```text
내 Windows PC에서 easy-whisperjav가 사용할 WhisperJAV와 로컬 Ollama 환경을 구성해줘.

먼저 GPU 및 드라이버(nvidia-smi가 해당하는 경우), git, FFmpeg, Python, Ollama 설치 상태와 디스크 공간을 확인해. 내 하드웨어와 WhisperJAV 릴리스 요구사항에 맞는 Python 환경을 사용해.
WhisperJAV 공식 GitHub의 설치 절차를 읽고 릴리스 체크아웃과 공식 설치 스크립트로 분리된 환경에 설치해. NVIDIA라면 해당 환경에서 공식 NVIDIA 가속 옵션을 사용해. 기존 가속 PyTorch를 덮어쓰는 패키지 업그레이드를 피하고, 필요한 경우 설치 위치와 가속 옵션을 먼저 알려줘.
설치 후 whisperjav --check를 실행하고 whisperjav --help와 whisperjav-translate --help가 동작하는지 확인해.
Ollama가 로컬에서 실행되는지 /api/tags로 확인해. 하드웨어에 맞으며 일본어와 한국어를 지원하는 설치 모델을 우선 선택해. 모델이 없으면 내게 모델 이름과 예상 다운로드 크기를 알려준 뒤 다운로드해. 번역 테스트는 로컬 /api/chat에서 think: false로 진행해.
개인 미디어 전체를 처리하지 말고 짧은 테스트 파일 한 개만 확인해. 자막 전체를 출력하지 말고 UTF-8과 타임스탬프만 확인해. 마지막에 easy-whisperjav에 입력할 WhisperJAV 경로, Ollama 주소, 모델 이름을 알려줘.
```

## 빌드, 테스트 및 배포

저장소 루트의 PowerShell에서 실행합니다.

```powershell
dotnet build
dotnet test
dotnet run --project src/EasyWhisperJav
dotnet publish src/EasyWhisperJav -c Release -r win-x64 --self-contained true -o publish
```

배포용 단일 파일은 `publish/easy-whisperjav.exe`입니다. 자체 포함 배포에도 WhisperJAV와 Ollama 설치는 필요합니다.

## English overview

A Windows WPF wrapper for an existing WhisperJAV and local Ollama installation. Queue media via drag and drop, save audio translations as SRT, and combine speech and on-screen text translations as ASS. Video OCR can use an NVIDIA GPU and retry on the CPU if GPU OCR fails.

[MIT License](LICENSE)
