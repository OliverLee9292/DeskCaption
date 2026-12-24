<div align="center">

<img src="docs/images/logo.png" width="96" alt="">

# 모두의 자막

**PC에서 나는 소리를 실시간 자막과 번역으로 보여 주는 Windows 앱입니다.**<br>
화상회의, 웨비나, 동영상에 쓸 수 있습니다. 내 PC에서 실행되고 계정이 필요 없습니다. 영어 이름은 DeskCaption입니다.

[![ci](../../actions/workflows/ci.yml/badge.svg)](../../actions/workflows/ci.yml)
![Windows 10, 11](https://img.shields.io/badge/Windows-10%20%7C%2011-2f6fed)
[![라이선스: 비상업 용도 무료](https://img.shields.io/badge/license-PolyForm%20Noncommercial-2f6fed)](COMMERCIAL.ko.md)

[English](README.md) · **한국어**

<a href="../../releases/latest/download/DeskCaption-Personal-ko.exe"><img src="docs/images/download.ko.svg" height="52" alt="Windows용 모두의 자막 내려받기"></a>

<sub>2.4MB · Windows 10, 11 · 대부분의 PC에서 관리자 권한 없이 설치 · 비상업 용도 무료<br>
<a href="#개인용">세 단계로 시작하기</a> · <a href="#서버용">팀에서 쓰는 서버</a></sub>

<img src="docs/images/demo.ko.gif" width="820" alt="화상회의 화면. 영어, 일본어, 스페인어로 말하는 동안 자막 창에 문장이 나오고, 문장마다 아래에 한국어 번역이 붙는다.">

<sub>실제 자막 창에 예시 문장을 넣은 화면입니다. 속도는 그래픽카드 없이 <a href="docs/benchmarks.md">측정한 값</a>에 맞췄습니다.</sub>

</div>

## 내려받기

릴리스마다 같은 네 파일이 올라갑니다. 한국어판과 영어판은 같은 프로그램이고, 언어는 앱에서 바꿀 수 있습니다.

| | 한국어 | English |
|---|---|---|
| **개인용**<br>앱 하나면 됩니다. PC에서 모델을 돌리거나 내 API 키를 씁니다 | [`DeskCaption-Personal-ko.exe`](../../releases/latest/download/DeskCaption-Personal-ko.exe) | [`DeskCaption-Personal-en.exe`](../../releases/latest/download/DeskCaption-Personal-en.exe) |
| **서버용**<br>PC 한 대에 설치하는 서버와 팀원에게 나눠 줄 앱입니다. 그래픽카드가 있는 PC가 알맞습니다 | [`DeskCaption-Server-ko.zip`](../../releases/latest/download/DeskCaption-Server-ko.zip) | [`DeskCaption-Server-en.zip`](../../releases/latest/download/DeskCaption-Server-en.zip) |

64비트 Windows 10과 11에서 실행됩니다. 파일 해시는 같은 곳의 `SHA256SUMS.txt`에 있습니다.

**개인 용도와 비영리 목적으로는 무료입니다.** 회사 업무에 쓰려면 [상업용 라이선스](COMMERCIAL.ko.md)가 필요합니다.

## 시작하기

### 개인용

1. [**앱을 내려받아**](../../releases/latest/download/DeskCaption-Personal-ko.exe) 엽니다. 새로 나온 프로그램이고 아직 서명이 없어서 브라우저와 Windows가 한 번씩 막습니다.
   - **Edge:** 파일 옆의 ⋯ → **유지** → **삭제** 옆 화살표 → **그래도 계속**. **Chrome**은 보통 묻지 않습니다.
   - **Windows:** **추가 정보** → **실행**. 이런 단추가 없으면 [이유와 해결 방법](docs/ko/personal.md#브라우저나-windows가-파일을-막을-때)을 보세요.
2. **다음**을 누르고 **내려받기**를 누릅니다. 말을 글로 바꾸고 번역하는 AI 파일(모델)을 받는 단계입니다. PC에 맞는 것을 이미 골라 두었습니다.
3. **자막 시작**을 누르고 소리가 나는 것을 틀어 보세요.

모델은 처음 한 번 1.9GB를 받습니다. 앞의 0.5GB만 받으면 자막을 볼 수 있고 초당 3MB인 회선에서 3분 걸립니다. PC가 느리면 모델 대신
유료 온라인 서비스의 이용 코드(API 키)를 넣어 쓸 수도 있습니다. 앱은 바탕 화면에 바로가기를 만들며 설치되므로 내려받은 파일은 지워도 됩니다. [개인용 안내](docs/ko/personal.md)

### 서버용

1. 늘 켜 두는 PC를 고릅니다. 메모리 8GB 이상인 NVIDIA 그래픽카드가 있으면 좋습니다. 없으면 PC 한두 대에 알맞습니다.
2. 그 PC에서 [서버용 파일](../../releases/latest/download/DeskCaption-Server-ko.zip)의 압축을 풀고 `install.cmd`를 더블클릭합니다. Python이 없으면 설치하고, 모델을 내려받아
   시험한 뒤, 원하면 Windows와 함께 서버가 시작되게 합니다. 묻는 말에는 대괄호 안의 답이 맞으면 Enter만 누르세요. 이 PC의 사내망 주소는 모든
   초대에 들어가므로 나중에 바뀌면 안 됩니다.
3. `invite.cmd`를 더블클릭하고 쓸 사람의 이름을 적습니다. 만들어진 폴더를 복사해 그 사람에게 줍니다.

받은 사람은 그 폴더의 앱을 열고 **연결**을 누르면 됩니다. [서버용 안내](docs/ko/server.md)

> 서버 2.0은 NVIDIA RTX 5080과 프로세서에서 실제 모델로 시험했습니다. PC 8대가 동시에 쓸 때 문장이 끝나고 번역이 나오기까지 중앙값이 0.44초였습니다.
> 설치 마지막에 두 모델을 내 PC에서 시험합니다. [시험한 것과 못 한 것](docs/ko/server.md#시험한-것과-못-한-것)

## 특징

- **어떤 프로그램의 소리든 받아씁니다.** PC에서 나는 소리를 듣기 때문에 Teams, Zoom, 브라우저, 동영상 플레이어를 가리지 않습니다. 마이크는 쓰지 않습니다.
- **소리가 밖으로 나가지 않습니다.** 모델을 PC에서 돌리면 소리도 글자도 PC 밖으로 나가지 않습니다. 사용 기록을 수집하지 않고 계정도 필요 없습니다. [무엇을 보내고 저장하나](PRIVACY.ko.md)
- **그래픽카드가 없어도 됩니다.** 추천 모델은 프로세서만으로 받아쓰기와 번역을 합니다. [측정값](docs/benchmarks.md)
- **14개 언어를 알아듣습니다.** 추천 모델 기준이며 Whisper로 바꾸면 약 100개입니다. [언어 목록](docs/ko/personal.md#언어)
- **문장마다 번역이 붙습니다.** 19개 언어로 번역하고 원문을 바로 위에 같이 보여 줍니다.
- **방식은 언제든 바꿀 수 있습니다.** PC의 모델, 내 API 키(OpenAI, Groq, OpenRouter, Anthropic, DeepL, Gemini, Ollama, LM Studio), 팀 서버 중에서 고릅니다.
- **그래픽카드 한 장을 팀이 같이 씁니다.** 서버 한 대가 동시에 PC 8대까지 자막을 보내고, 한도는 늘릴 수 있습니다. 초대는 사람마다 따로 만들고 따로 취소합니다.
- **설정이 끝나면 바로 확인해 줍니다.** PC 사양을 보고 맞는 모델을 내려받은 뒤, 짧은 녹음을 실제로 받아써 보고 나서 준비됐다고 알립니다.
- **자막을 저장할 수 있습니다.** 텍스트, 자막 파일(SRT), Markdown으로 저장합니다.

## 어떤 방식이 맞을까

| | 이 PC에서 | 내 API 키로 | 팀 서버로 |
|---|---|---|---|
| **이럴 때** | 혼자 쓰면서 소리를 밖으로 보내고 싶지 않을 때 | PC가 느려 모델을 돌리기 어려울 때 | 여러 명이 그래픽카드 한 장을 같이 쓸 때 |
| **PC 밖으로 나가는 것** | 없음 | 말소리와 번역할 문장. 고른 서비스로 보냅니다 | PC에서 나는 소리. 암호화해서 팀 서버로만 보냅니다 |
| **비용** | 없음 | 말소리 1시간에 약 0.04~0.27달러, 번역은 별도 | 서버 PC |
| **필요한 것** | 코어 4개와 메모리 12GB, 또는 메모리 4GB 이상인 그래픽카드 | 인터넷 | 늘 켜 두는 PC 한 대. NVIDIA 그래픽카드가 있으면 좋음 |

## 정확도와 속도

Intel Core Ultra 7 265K에서 **그래픽카드를 쓰지 않고** 측정했습니다. 공개 녹음([FLEURS](https://huggingface.co/datasets/google/fleurs))을
앱이 쓰는 코드 그대로 처리했습니다.

| | 한국어 | 영어 | 일본어 | 중국어 |
|---|---|---|---|---|
| 받아쓰기 오류 | 글자의 2.9% | 단어의 4.5% | 글자의 5.3% | 글자의 9.4% |

| 문장이 끝난 뒤 | 절반은 | 95%는 |
|---|---|---|
| 자막 | 0.7초 안에 | 0.9초 안에 |
| 번역 | 1.8초 안에 | 3.1초 안에 |

오류율은 언어마다 녹음 50개로, 시간은 영어 녹음 20개를 실제 속도로 틀고 한국어로 번역해 쟀습니다. 두 모델이 쓰는 메모리는 합쳐서 2.6GB입니다.
번역 품질은 chrF로 영어→한국어 36점, 한국어→영어 58점입니다. 사람이 한 번역과 글자가 얼마나 겹치는지를 0~100점으로 재는 지표로, 아주 좋은 번역도
60점을 넘는 일이 드물고 한국어로 옮길 때는 더 낮게 나옵니다. 낱말 하나가 중요한 대목에서는 함께 나오는 원문을 확인하세요.

다른 모델과 그래픽카드의 측정값, 측정 방법, 직접 재는 방법은 [벤치마크](docs/benchmarks.md)(영어)에 있습니다.

## 다른 프로그램과 비교

| | 모두의 자막 | [Windows 라이브 캡션](https://support.microsoft.com/en-us/windows/use-live-captions-to-better-understand-audio-b52da59c-14b8-4031-aeeb-f6a47e6055df) | [LiveCaptions Translator](https://github.com/SakiRinn/LiveCaptions-Translator) |
|---|---|---|---|
| 지원하는 Windows | 10, 11 | 11 22H2 이상 | 11 22H2 이상 |
| 받아쓰기 | 공개 모델. PC, API, 팀 서버 중에서 고름 | Microsoft 모델, PC에서 | Windows 라이브 캡션의 결과를 씀 |
| 번역 | 19개 언어로, 어느 PC에서나 | 영어와 중국어로, Copilot+ PC에서만 | 여러 번역 서비스와 로컬 모델 |
| 인터넷 없이 | 됨 | 됨 | 로컬 번역 모델을 쓰면 됨 |
| 서버 한 대로 여러 PC에 제공 | 됨 | 안 됨 | 안 됨 |
| 마이크 | 안 씀 | 고를 수 있음 | Windows 라이브 캡션을 따름 |
| 설치 | 파일 하나 | Windows에 포함 | Windows 라이브 캡션을 설정한 뒤 프로그램 하나 |

2026년 12월에 위 링크의 문서를 보고 정리했습니다. 내 말을 자막으로 보고 싶거나 Copilot+ PC에서 영어 번역만 필요하다면 Windows 라이브 캡션이 더 간단합니다.

## 작동 방식

```mermaid
flowchart LR
  A[PC에서 나는 소리] --> B[음성 감지] --> C[문장으로 나누기] --> D[받아쓰기] --> E[번역] --> F[자막 창]
```

말이 자연스럽게 끊기는 곳에서 문장을 나눕니다. 문장이 길어지면 더 짧게 쉬는 곳에서도 나눕니다. 모델은
[llama.cpp](https://github.com/ggml-org/llama.cpp)와 [whisper.cpp](https://github.com/ggml-org/whisper.cpp)가 별도 프로세스로 돌립니다. 그래픽
드라이버가 멈춰도 모델만 다시 시작하고 앱은 계속 돌아갑니다. 자세한 내용은 [구조](docs/architecture.md)와 [설계 결정](docs/decisions.md)(영어)에 있습니다.

## 문서

| | |
|---|---|
| **사용하기** | [개인용 안내](docs/ko/personal.md) · [문제 해결](docs/ko/troubleshooting.md) · [개인정보](PRIVACY.ko.md) · [도움 받기](SUPPORT.md)(영어) |
| **서버 운영** | [설치](docs/ko/server.md) · [설정](docs/ko/configuration.md) · [운영](docs/ko/operations.md) · [보안](docs/ko/security.md) |
| **내부 구조**(영어) | [구조](docs/architecture.md) · [설계 결정](docs/decisions.md) · [프로토콜](docs/protocol.md) · [벤치마크](docs/benchmarks.md) · [품질 기준](docs/quality.md) |
| **참여**(영어) | [기여 안내](CONTRIBUTING.md) · [바뀐 점](CHANGELOG.md) · [보안 정책](SECURITY.md) · [행동 강령](CODE_OF_CONDUCT.md) |

## 알아 둘 점

- 내 목소리는 자막에 나오지 않고 PC를 음소거하면 자막도 나오지 않습니다. 누가 말했는지는 구분하지 않습니다. [알려진 한계](docs/ko/personal.md#알아-둘-점)
- 내가 참여하거나 들어도 되는 대화에만 쓰세요. 다른 사람의 말을 저장하거나 온라인 서비스로 보내려면 동의가 필요할 수 있습니다.
- 자막과 번역은 AI 모델이 만들기 때문에 틀릴 수 있습니다. 의료, 법률, 안전에 관한 판단을 여기에만 맡기지 마세요.

## 직접 빌드하기

```powershell
Set-ExecutionPolicy -Scope Process Bypass -Force   # 이 창에서만
.\scripts\setup_dev.ps1       # .NET SDK는 tools\에, 서버와 시험 도구는 server\.venv에
.\app\build.ps1 -Test         # artifacts\DeskCaption.exe
.\scripts\package.ps1         # 배포 파일 네 개를 artifacts\release에
```

나머지는 [CONTRIBUTING.md](CONTRIBUTING.md)(영어)에 있습니다. 버그 신고, 다른 그래픽카드에서 측정한 값, 화면 번역이 가장 큰 도움이 됩니다.

## 라이선스

Copyright (c) 2026 Oliver Lee. 소스는 [PolyForm Noncommercial License 1.0.0](LICENSE)으로 공개합니다. 개인, 학교, 자선단체, 공공기관은 무료로 쓸 수 있습니다. 회사와
프리랜서처럼 돈을 버는 일에 쓰는 경우에는 상업용 라이선스가 필요합니다. [누구에게 필요하고 어떻게 받나](COMMERCIAL.ko.md)

모델과 라이브러리에는 각각의 라이선스가 있고 모두 상업적으로 쓸 수 있습니다. [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)에 정리했습니다.
제품 이름은 각 회사의 것이며 이 프로젝트는 그 회사들과 관계가 없습니다.
