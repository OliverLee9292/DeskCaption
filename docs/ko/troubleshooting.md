# 문제 해결

[English](../en/troubleshooting.md)

서버 쪽 문제는 `deskcaption-server doctor`부터 실행해 보세요([어디에 적는지](server.md#설치)). 대부분의 문제와 해결 방법을 알려 줍니다. 로그는 서버의 `server\logs\server.log`와 각
PC의 `%LOCALAPPDATA%\DeskCaption\app.log`에 있습니다.

## 앱

### 듣고 있다고 나오는데 자막이 없음

| 원인 | 해결 |
|---|---|
| PC가 음소거 상태 | 음소거를 푸세요. 소리는 작아도 됩니다. |
| 다른 장치에서 소리가 남 | 앱은 Windows의 기본 재생 장치를 듣고, 다른 장치에서만 소리가 나면 그쪽으로 바꿉니다. **설정 → 소리**에서 장치를 직접 골랐다면 지금 소리가 나는 장치나 *자동*으로 바꾸세요. |
| 음악만 나오거나 조용함 | 말소리가 있어야 자막이 나옵니다. |
| 팀 서버에 일이 밀림 | 서버 관리자에게 알려 주세요. `/health`의 `asr_queue`가 늘어납니다. [서버 설정](configuration.md#문장이-끝나는-곳)을 보세요. |

### 이 PC의 모델로 쓰는데 자막이 늦음

| 원인 | 해결 |
|---|---|
| 모델을 돌리기에 PC가 느림 | **설정 → 받아쓰기와 번역**에서 작은 모델이나 API 키로 바꾸세요. **이 PC에서 다시 시험**을 누르면 속도를 잴 수 있습니다. |
| 다른 프로그램이 그래픽카드를 쓰고 있음 | 그 프로그램을 닫거나 **실행 장치**를 프로세서로 바꾸세요. |
| 쉬지 않고 길게 말함 | 말하는 도중에는 파란 글자로 보입니다. 다듬은 글과 번역은 문장이 끝난 뒤, 늦어도 12초 뒤에 나옵니다. |

### 온라인 서비스가 거절함

| 원인 | 해결 |
|---|---|
| 키가 틀렸거나 지워짐 | 서비스 페이지에서 새로 만들어 **설정 → 받아쓰기와 번역**에 넣으세요. |
| 남은 금액이 없거나 한도를 넘음 | 앱이 알려 주고 서비스 페이지를 열어 줍니다. 무료 요금제에는 분당 또는 하루 한도가 있는 일이 많습니다. |
| 회사망이 주소를 막음 | 이 PC의 모델을 쓰거나 관리자에게 문의하세요. |

### 팀 서버에 계속 연결하는 중

| 원인 | 해결 |
|---|---|
| 서버가 꺼져 있음 | 서버에서 `Get-Service DeskCaption`을 실행하고 `server\logs\service.err.log`를 보세요. |
| 방화벽 | PC에서 `Test-NetConnection 192.168.0.10 -Port 18443`을 실행하면 `TcpTestSucceeded : True`가 나와야 합니다. 서버의 방화벽 규칙과 네트워크 종류를 확인하세요. 회사 보안 프로그램에 방화벽이 따로 있을 수도 있습니다. |
| 서버의 주소나 인증서가 바뀜 | 새 초대가 필요합니다. 서버에서 `invite.cmd`를 열고 전에 쓰지 않은 이름을 적으세요. |
| *서버 사용자가 많습니다* | 서버의 `server\config.json`에서 첫 `{` 뒤에 `"max_sessions": 12,`를 넣고, 관리자 PowerShell에서 `Restart-Service DeskCaption`을 실행하세요. [설정 전체](configuration.md#설정-항목) |

### 새 코드를 달라고 함

초대가 취소됐거나 서버의 데이터가 새로 만들어졌습니다. 서버에서 `invite.cmd`로 새로 만드세요. 전에 쓰지 않은 이름이어야
합니다. 예: `홍길동 2`

### 업데이트를 권하지 않음

- 서버에 올라 있는 버전이 앱보다 높아야 합니다. `https://<주소>:<포트>/app/version`에서 볼 수 있습니다. 서버를 설치하면 함께 든 앱이 올라가고,
  직접 올리려면 `deskcaption-server publish-app`을 씁니다.
- 앱은 켤 때 확인합니다. 닫았다가 다시 여세요.
- 업데이트하지 못한 이유는 `app.log`에 있습니다.

### 브라우저, Windows, 백신 프로그램이 파일을 막음

새로 나온 프로그램이고 아직 서명이 없어서 그렇습니다. Edge, Chrome, Windows에서 [무엇을 누르는지](personal.md#브라우저나-windows가-파일을-막을-때) 보세요.
회사 전체에 나눠 준다면 [앱에 서명](server.md#앱-나눠-주기)하거나 보안 프로그램에서 허용하세요.

### 'ZIP 파일 안에서 바로 열었습니다'

Windows는 ZIP 파일에서 연 파일 하나만 꺼내므로 앱이 옆에 있던 초대를 찾지 못합니다. ZIP 파일을 오른쪽 클릭해 **압축 풀기**를 고르고, 풀린 폴더에서 앱을
여세요.

## 서버를 설치할 때

| 메시지 | 해결 |
|---|---|
| `이 PC가 네트워크의 인증서를 신뢰하지 않아 내려받지 않았습니다` | 회사망이 자체 인증서로 연결을 검사하는데 Windows가 그 인증서를 모릅니다. 관리자에게 Windows 인증서 저장소에 설치해 달라고 하세요. |
| `프록시가 거부했습니다` | `$env:HTTPS_PROXY = "http://사용자:비밀번호@프록시:포트"`를 실행한 뒤 다시 설치하세요. |
| `파일 대신 웹 페이지가 왔습니다` | 회사망이 내려받기를 막고 있습니다. [인터넷 없이 설치](server.md#인터넷-없이-설치하기)하세요. |
| `이 네트워크에서 내려받은 횟수가 많아` | Hugging Face는 주소마다 횟수를 제한합니다. 설치 프로그램이 다른 곳에서도 받아 봅니다. 안 되면 기다렸다가 다시 실행하세요. |
| `다른 설치가 진행 중입니다` | 끝날 때까지 기다리세요. 열어 둔 창이 없다면 작업 관리자에서 `deskcaption-server.exe`를 찾아보세요. |
| `... 파일이 없습니다. 백신 프로그램이 지웠을 수 있습니다` | 백신 프로그램에서 `runtime\` 폴더를 허용하고 다시 설치하세요. |
| pip: `CERTIFICATE_VERIFY_FAILED` | 오래된 pip은 Windows의 인증서를 쓰지 않습니다. `install.cmd`는 알아서 처리합니다. 직접 실행할 때는 `python -m pip --use-feature=truststore ...`로 하세요. |
| `디스크 공간이 부족합니다` | 공간을 비우고 다시 실행하세요. 필요한 크기에는 남겨 둘 2GB가 들어 있습니다. |
| `... 파일이 손상되었습니다` 또는 `인증서와 맞지 않습니다` | 백업에서 `server\certs\`를 되살리세요. 백업이 없으면 `deskcaption-server setup --new-certificate`를 실행하고 초대를 새로 만드세요. |
| `복사가 덜 됐을 수 있습니다` | 모델 파일이 원본보다 작습니다. 일부러 다른 판을 둔 것이 아니라면 메시지에 나온 명령을 실행하세요. |
| `이 PC의 모든 사용자가 ... 바꿀 수 있는데` | 서비스가 이 파일을 최고 권한으로 실행하게 됩니다. 메시지대로 하세요. 이유는 [서버 보안](security.md#직접-할-일)에 있습니다. |
| `이 시스템에서 스크립트를 실행할 수 없으므로` | `install.cmd`와 `install-service.cmd`를 쓰세요. 이 설정과 상관없이 실행됩니다. |

## 서버를 쓸 때

로그는 영어로 남으므로 메시지도 영어로 적었습니다.

| 나타나는 것 | 해결 |
|---|---|
| `llama-server did not start: ... Visual C++ runtime` | <https://aka.ms/vc14/vc_redist.x64.exe>에서 내려받아 설치하세요. |
| `llama-server did not start: it crashed` 또는 `exit code ...` | 이유는 `server\logs\llm.log`에 있습니다. 그래픽 드라이버를 업데이트하고 `deskcaption-server setup`을 실행하세요. 그래도 안 되면 `deskcaption-server setup --llama llama-vulkan` |
| `cublas64_12.dll is not found or cannot be loaded` | NVIDIA 라이브러리가 없습니다: `server\.venv\Scripts\python.exe -m pip install --require-hashes -r server\requirements-nvidia.txt` |
| `port 18443 cannot be used: another program uses it` | 그 프로그램을 닫거나, `deskcaption-server setup --port 18444`와 `install-service.cmd`를 차례로 실행하고 초대를 새로 만드세요. |
| `서버가 아직 시작하는 중이거나 이전 주소, 포트, 인증서로 실행되고 있습니다` | 1분쯤 기다리세요. 계속 나오면 `Restart-Service DeskCaption` |
| 자막은 나오는데 번역이 없음 | 이유는 `server.log`에 있습니다. 서버는 문장마다 다시 시도합니다. |
| 다른 AI 프로그램을 돌리면 모두 느려짐 | 그래픽 메모리가 가득 찼습니다. [서버 설정](configuration.md#같은-카드를-쓰는-다른-프로그램)을 보세요. |
| 그래픽카드로는 전혀 안 됨 | `deskcaption-server setup --processor`로 우선 프로세서에서 돌리세요. 되돌리려면 `deskcaption-server setup --speech turbo --translation gemma --llama llama-cuda-13.5` |
| `giving up on the speech model` | 그래픽카드나 드라이버가 답하지 않았습니다. 서비스가 서버를 다시 시작합니다. 자주 생기면 드라이버를 업데이트하세요. |
