# 팀 서버 설치

[English](../en/server.md)

PC 한 대가 사무실 전체의 받아쓰기와 번역을 맡습니다. NVIDIA 그래픽카드가 있는 PC가 알맞습니다. 다른 PC에서는 작은 앱만 실행합니다. 설치에는 1시간쯤 걸리고
대부분은 내려받는 시간입니다.

- [준비할 것](#준비할-것)
- [설치](#설치)
- [Windows와 함께 시작하기](#windows와-함께-시작하기)
- [앱 나눠 주기](#앱-나눠-주기)
- [다른 PC에서 확인하기](#다른-pc에서-확인하기)
- [업데이트](#업데이트)
- [인터넷 없이 설치하기](#인터넷-없이-설치하기)
- [제거](#제거)
- [시험한 것과 못 한 것](#시험한-것과-못-한-것)

## 준비할 것

| | |
|---|---|
| PC | 늘 켜 두는 64비트 PC. Windows 10, 11 또는 Windows Server 2019 이상. 사내망에서 **바뀌지 않는 주소**가 필요합니다. 이 주소가 모든 초대에 들어갑니다. |
| 그래픽카드 | 메모리 8GB 이상인 NVIDIA 카드. 16GB면 다른 프로그램도 같이 쓸 여유가 있습니다. 드라이버는 580 이상. 4GB 이상인 카드나 528 이상인 드라이버에서도 설치되지만 더 느리거나 작은 구성으로 돌아갑니다. |
| 카드가 없으면 | 모두 프로세서로 돌립니다. PC 한두 대에 알맞고 자막이 몇 초 늦습니다. |
| 메모리, 디스크 | 메모리 16GB, 빈 공간 20GB. SSD를 권합니다 |
| Python | 3.11, 3.12, 3.13 중 하나(64비트). 없으면 `install.cmd`가 물어보고 내 계정에 설치합니다. [python.org](https://www.python.org/downloads/windows/)에서 직접 받아도 됩니다. |
| 네트워크 | 앱은 포트 하나(18443/TCP)로 연결합니다. 설치할 때만 인터넷이 필요하고, 돌아가는 서버는 인터넷을 쓰지 않습니다. |

## 설치

1. [`DeskCaption-Server-ko.zip`](../../../../releases/latest/download/DeskCaption-Server-ko.zip)을 내려받습니다. 파일을 오른쪽 클릭해 **압축 풀기**를
   고르고 `D:\DeskCaption`처럼 계속 둘 곳에 풉니다. ZIP 파일 안에서 바로 열면 설치되지 않습니다.
2. 풀린 폴더에서 `install.cmd`를 더블클릭합니다. 아직 서명하지 않은 파일이라 *파일 열기 - 보안 경고* 창이 나옵니다. **실행**을 누르세요.

Python이 없으면 설치하고, `server\.venv`를 만들고, 버전과 해시가 `server\requirements*.txt`에 정해진 패키지를 설치한 뒤 `deskcaption-server setup`을 시작합니다. 그다음에는
하드웨어를 확인하고, 주소와 번역할 언어를 묻고, 무엇을 내려받을지 보여 준 뒤 나머지를 알아서 합니다. 대괄호 안의 답이 맞으면 Enter만 누르세요.
주소는 모든 초대에 들어갑니다. 주소가 바뀌면 초대를 모두 새로 만들어야 하므로, 네트워크 담당자에게 이 PC의 주소를 고정해 달라고 하세요.

```
이 PC: NVIDIA GeForce RTX 4070, 드라이버 581.29, 그래픽 메모리 11200 / 12282 MB 사용 가능; 메모리 32GB; 프로세서 스레드 16개
다른 PC가 이 PC에 접속할 때 쓸 주소 [192.168.0.10]:
어느 언어로 번역할까요? ko 한국어, en 영어, ja 일본어, ...
언어 [ko]:
필요한 파일(이미 있는 파일은 내용을 확인하며 1분쯤 걸릴 수 있습니다):
  Whisper large-v3-turbo(음성 인식): 1.62GB, 라이선스 MIT
  Gemma 4 E4B(번역): 4.98GB, 라이선스 Apache-2.0
  llama.cpp(CUDA 13.5용): 0.66GB, 라이선스 MIT, NVIDIA 파일은 CUDA EULA
7.3GB를 D:\DeskCaption 폴더에 내려받을까요? [Y/n]
```

마지막에 문장 하나를 받아쓰고 번역해 봅니다. 그다음 [Windows와 함께 서버를 시작할지](#windows와-함께-시작하기) 묻습니다. 여기까지 마치면
[초대를 만들](#앱-나눠-주기) 수 있습니다.

소스 코드로도 설치할 수 있습니다. `scripts\install_server.ps1`, `scripts\install_service.ps1`을 차례로 실행하세요. 이때는 설치가 끝나면 초대 코드가
나옵니다.

중간에 멈췄다면 다시 실행하세요. 받던 곳부터 이어받고 설정, 초대, 인증서는 그대로 둡니다.

**그 밖의 일은 명령으로 합니다.** 탐색기에서 서버 폴더를 열고 위쪽 주소 표시줄에 `powershell`을 적고 Enter를 누르면 명령을 적을 창이 열립니다. 이
안내에서는 `server\.venv\Scripts\deskcaption-server.exe`를 줄여서 `deskcaption-server`라고 씁니다. 열린 창에서 짧은 이름을 쓰려면:

```powershell
Set-Alias deskcaption-server .\server\.venv\Scripts\deskcaption-server.exe
```

`install.cmd` 뒤에 적은 옵션은 setup으로 넘어갑니다.

| setup 옵션 | 뜻 |
|---|---|
| `--host`, `--port` | 이 서버의 주소와 포트. 나중에 바꿀 때도 씁니다 |
| `--language ko` | 번역할 언어 |
| `--processor` | 그래픽카드를 쓰지 않음(`install.cmd -Processor`는 NVIDIA 라이브러리도 받지 않음) |
| `--speech turbo\|small`, `--translation gemma\|hy-mt3`, `--llama ...` | 모델과 프로그램을 직접 고름. [서버 설정](configuration.md#모델) 참고 |
| `--from 폴더` | 폴더에 있는 파일을 씀. [아래](#인터넷-없이-설치하기) 참고 |
| `--yes` | 묻지 않고 권하는 답을 씀 |
| `--no-test` | 마지막에 모델을 시험하지 않음 |
| `--new-certificate` | 인증서를 새로 만듦. 모든 앱에 새 초대가 필요해집니다 |

지금 창에서 서버를 켜 보려면 `deskcaption-server run`을 실행하세요. Ctrl+C로 끝냅니다.

## Windows와 함께 시작하기

`install.cmd`가 마지막에 물어봅니다. 나중에 하려면 `install-service.cmd`를 더블클릭하세요. Windows가 관리자 권한을 물으면 **예**를 누릅니다.

PC와 함께 시작하고 오류가 나면 다시 시작하는 `DeskCaption` 서비스를 등록하고 Windows 방화벽에서 포트를 엽니다.
`.\install-service.cmd -FirewallProfile Domain,Private`로 실행하면 그 종류의 네트워크에서만 포트가 열립니다. 서비스를 돌리는 프로그램은
[NSSM](https://nssm.cc) 2.24이고 SHA-256이 정해진 값과 같을 때만 씁니다. 인터넷이 없는 PC라면 받아 둔 파일을 적어 주세요:
`.\install-service.cmd -Nssm C:\folder\nssm.exe`

이 PC의 다른 사용자는 서버 폴더를 열 수 없게 됩니다. 서비스가 모든 권한으로 돌아가서, 여기 파일을 바꿀 수 있는 사람은 PC도 마음대로 할 수 있기
때문입니다. 관리자와, 이 설치를 실행한 관리자 계정만 폴더를 열 수 있습니다. 그래서 설치는 관리자 권한이 있는 계정으로 로그인해서 하세요. 다른 사람이
관리자 암호를 대신 넣어 주면, 내 계정으로는 이 폴더와 `invite.cmd`를 열 수 없게 됩니다.

1분쯤 뒤에 모두 점검합니다.

```powershell
deskcaption-server doctor
```

부분마다 한 줄씩 결과를 보여 주고 잘못된 곳은 어떻게 고치는지 알려 줍니다.

## 앱 나눠 주기

앱 `DeskCaption.exe`는 받은 파일 안에 있습니다. 설치할 때 서버에도 올려 두었기 때문에 앱은 서버에서 업데이트를 받습니다. 나눠 주는 방법은 두
가지입니다.

- **폴더로.** `invite.cmd`를 더블클릭하고 이름을 적으면 `clients\` 안에 앱과 초대가 함께 든 폴더가 생깁니다. 폴더를 통째로 복사해 주면, 받은 사람은
  폴더의 앱을 열고 **연결**을 누르면 됩니다. 코드는 이미 채워져 있습니다. 여러 명이 폴더 하나를 같이 받아도 되며 그때는 모두 같은 초대를 씁니다. 다른 곳에 만들려면
  `deskcaption-server make-client E:\공유\리서치팀`을 실행하세요.
- **한 사람에게 코드 하나씩.** `deskcaption-server invite --name "김민수"`는 코드를 보여 줍니다. 코드와 함께 서버 폴더의
  `DeskCaption.exe`를 보내세요. 받은 사람은 앱을 열고 **팀 서버의 초대 코드가 있습니다**를 누른 뒤, 코드를 붙여 넣고 **연결**을 누릅니다.

앱은 처음에 원문만 보여 줍니다. 번역도 보려면 자막 창에서 **번역 켜기**나 Ctrl+T를 누릅니다.

초대가 있으면 서버를 쓸 수 있습니다. 비밀번호처럼 전달하고, 필요 없어지면 [취소](operations.md#초대)하세요.

앱에 서명이 없어서 처음 실행할 때 *Windows의 PC 보호* 화면이 나올 수 있습니다. **추가 정보 → 실행**을 누르면 됩니다. 스마트 앱
컨트롤이 켜진 PC에서는 [실행되지 않습니다](personal.md#브라우저나-windows가-파일을-막을-때). 회사에 코드 서명 인증서가
있다면 앱에 서명한 뒤 그 파일을 올리세요: `deskcaption-server publish-app signed\DeskCaption.exe`. 폴더를 만들 때는
`make-client 폴더 --exe signed\DeskCaption.exe`입니다.

## 다른 PC에서 확인하기

1. `Test-NetConnection 192.168.0.10 -Port 18443`의 결과에 `TcpTestSucceeded : True`가 나와야 합니다.
2. 앱을 켜고 말소리가 있는 영상을 틀어 보세요. 문장이 끝나고 1초 안팎에 자막이 나옵니다.
3. **번역 켜기**를 누릅니다. 새 문장부터 아래에 번역이 붙습니다.

안 되면 [문제 해결](troubleshooting.md)을 보세요.

## 업데이트

1. 서비스를 멈춥니다. 관리자 PowerShell에서: `Stop-Service DeskCaption`
2. 새로 받은 ZIP 파일을 다른 곳에 풉니다. 그 안의 `DeskCaption-Server` 폴더에 든 것을 모두 복사해, 쓰던 서버 폴더(`install.cmd`가 있는 폴더)에
   덮어씁니다. 설정, 초대, 인증서, 모델은 받은 파일에 들어 있지 않으므로 그대로 남습니다.
3. `install.cmd`를 더블클릭하고, 마지막에 Windows와 함께 시작할지 물으면 그러겠다고 답합니다. 서비스도 다시 시작됩니다.

바뀐 것만 내려받고 새 앱도 서버에 올립니다. 앱은 스스로 다시 연결하고, 다음에 켤 때 업데이트할지 사용자에게 묻습니다.

**그래픽 드라이버를 새로 설치한 뒤에는** `install.cmd`를 다시 실행하고, 바뀐 것이 있으면 서비스를 다시 시작하세요.

**이전 버전으로 돌아가려면** 이전 버전의 파일로 위의 업데이트를 똑같이 합니다. 앱과 서버의
[통신 규격](../protocol.md)은 버전이 달라도 맞으므로 이미 업데이트한 앱도 계속 쓸 수 있습니다.

## 인터넷 없이 설치하기

인터넷이 되고 Python 버전이 같은 PC에서, 압축을 푼 폴더 안에서 실행합니다.

```powershell
python -m pip --use-feature=truststore download --require-hashes -r server\requirements-setup.txt -r server\requirements.txt -r server\requirements-nvidia.txt -d E:\packages
```

`--use-feature=truststore`는 오래된 pip이 Windows의 인증서를 쓰게 합니다. 회사망에서는 이 옵션이 필요할 수 있습니다.

서버에서는 이렇게 실행합니다.

```powershell
.\install.cmd -Packages E:\packages --from E:\models
```

처음에는 패키지를 설치한 뒤 멈추고, 필요한 모델 파일의 주소와 크기를 보여 줍니다. 그 파일을 `E:\models`에 넣고 같은 명령을 다시 실행하세요.
SHA-256으로 알아보므로 파일 이름은 달라도 됩니다.

회사 안의 복제 서버도 쓸 수 있습니다. Hugging Face 복제 서버는 `HF_ENDPOINT`, 프록시는 `HTTPS_PROXY`에 적습니다. 회사망이 자체 인증서로 연결을
검사한다면 그 인증서가 Windows 인증서 저장소에 있어야 하고, 보통은 이미 있습니다.

## 제거

관리자 PowerShell에서 `Stop-Service DeskCaption`, `sc.exe delete DeskCaption`, `Remove-NetFirewallRule -DisplayName "DeskCaption 18443"`을 차례로
실행하고 폴더를 지웁니다.

앱은 PC마다 Windows의 **설치된 앱**에서 제거합니다.

## 시험한 것과 못 한 것

2.0은 Windows 11, Python 3.11에서 실제 모델로 시험했습니다. 프로세서와 NVIDIA RTX 5080(드라이버 610)에서 모두 돌려 보았습니다. 자동 테스트는 Python
3.12와 3.13에서도 돌립니다. 아래는 2026-12-24에 RTX 5080에서 잰 값입니다.

| 받아쓰기, 번역 | 그래픽 메모리 | 문장이 확정되고 번역이 나올 때까지, 중앙값(95백분위) |
|---|---|---|
| `turbo`, `gemma`(8GB 이상 카드의 권장값) | 6.3GB | PC 8대 동시에 0.44초(1.2초) |
| `int8_float16`으로 돌린 `turbo`, `gemma` | 5.3GB | PC 4대 동시에 0.30초(1.1초) |
| Vulkan용 llama.cpp로 돌린 `turbo`, `gemma` | 6.0GB | PC 4대 동시에 0.31초(0.48초) |
| `small`, `hy-mt3` | 3.3GB | PC 4대 동시에 0.15초(0.31초) |

- **쉬는 시간.** 일이 없으면 모델이 카드에서 내려갔다가 다시 올라옵니다. 번역 모델은 파일이 아직 메모리에 남아 있으면 3초, 하드디스크에서 읽으면 길게는
  46초가 걸립니다. 서버 폴더를 SSD에 두세요. 카드를 다른 일에 쓰지 않으면 [`idle_unload_sec`](configuration.md)을 `0`으로 두어도 됩니다.
- **번역 프로그램이 멈추면** 30초 뒤에 알아채고 새로 띄웁니다. 시험에서는 빠진 문장이 없었습니다.
- **시험하지 못한 것:** RTX 5080이 아닌 카드, 580보다 오래된 드라이버에 맞춘 llama.cpp, 그래픽카드 자체가 응답하지 않는 상황.

Windows 서비스는 main 브랜치가 바뀔 때마다 새 Windows Server 2025에서 처음부터 끝까지 시험합니다. `install-service.cmd`로 등록하고, 자막과 번역을 받고, 강제로
끝냈을 때 다시 시작하는지, 멈춤과 제거가 위의 안내대로 되는지 봅니다. 관리자 권한 확인 창을 사람이 누르는 일과 PC를 다시 켠 뒤의
동작은 이 시험에 들어 있지 않습니다.

두 모델이 내 PC에서 되는지는 설치 마지막의 시험이 확인해 줍니다. 실패하면 나온 메시지와 `server\logs\llm.log`의 마지막 몇 줄을
[이슈](../../../../issues)로 알려 주세요.
