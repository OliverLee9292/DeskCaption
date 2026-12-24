using System;
using System.Globalization;

namespace DeskCaption
{
    /// Every text the user sees, in Korean and English. The language follows the one Windows shows this user and can be changed
    /// in the settings; windows opened afterwards use the new one.
    ///
    /// Korean rule: no particle directly after a variable (a device or service name may end in a vowel or a consonant).
    public static class T
    {
        /// The language this download was made for, "ko" or "en"; "" in a build for everybody.
        public static string Edition = "";

        /// "ko", "en" or "" for the one of this download, else of Windows.
        public static string Language
        {
            set
            {
                string l =
                    value == "ko" || value == "en" ? value
                    : Edition.Length > 0 ? Edition
                    : CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
                en = l != "ko";
            }
        }
        static bool en;
        public static bool IsEnglish => en;

        static string S(string ko, string english) => en ? english : ko;

        public static string AppName => S("모두의 자막", "DeskCaption");
        public static string ShortcutDescription =>
            S("PC에서 나오는 소리를 실시간 자막으로 보여 줍니다", "Live captions for the sound this PC plays");

        public static string InstallFailed(string why) => S("설치하지 못했습니다.\n", "Installation failed.\n") + why;

        public static string ExtractFirst =>
            S(
                "ZIP 파일 안에서 바로 열었습니다. ZIP 파일을 오른쪽 클릭해 압축을 모두 푼 뒤, 풀린 폴더에서 다시 여세요.",
                "You opened this inside a ZIP file. Right-click the ZIP file, choose Extract All, and open the program in the extracted folder."
            );

        public static string SettingsNotRead(string why) =>
            S(
                "다른 프로그램이 설정 파일을 쓰고 있어 시작하지 않았습니다. 잠시 뒤 다시 열어 주세요.\n",
                "Not started: another program is using the settings file. Try again in a moment.\n"
            ) + why;

        public static string ReplaceTeamApp =>
            S(
                "이 PC에는 팀 서버에 연결된 1.x 버전이 있습니다. 지금 연 파일에는 서버 주소가 없어서, 바꾸면 처음부터 설정해야 합니다.\n\n팀 서버를 계속 쓰려면 취소하고 관리자에게 새 설치 파일을 받으세요. 그래도 바꿀까요?",
                "This PC has version 1.x, connected to a team server. The file you opened has no server in it, so you would have to set up again.\n\nTo keep using the team server, cancel and ask your administrator for the new file. Replace it anyway?"
            );

        // ---------------- common ----------------
        public static string Back => S("뒤로", "Back");
        public static string Next => S("다음", "Next");
        public static string Cancel => S("취소", "Cancel");
        public static string Close => S("닫기", "Close");
        public static string TryAgain => S("다시 시도", "Try again");
        public static string Recommended => S("추천", "Recommended");
        public static string AppLanguage => S("앱 언어", "App language");

        public static string Size(long bytes)
        {
            double gb = bytes / 1e9;
            return gb >= 1000 ? (gb / 1000).ToString("0.0", CultureInfo.InvariantCulture) + " TB"
                : gb >= 100 ? gb.ToString("0", CultureInfo.InvariantCulture) + " GB"
                : gb >= 1 ? gb.ToString("0.0", CultureInfo.InvariantCulture) + " GB"
                : (bytes / 1e6).ToString("0", CultureInfo.InvariantCulture) + " MB";
        }

        public static string TimeLeft(double seconds) =>
            seconds < 60 ? S("1분 안에 끝남", "less than a minute left")
            : seconds < 3600 ? S($"약 {seconds / 60:0}분 남음", $"about {seconds / 60:0} min left")
            : S(
                $"약 {(int)(seconds / 3600)}시간 {(int)(seconds % 3600 / 60)}분 남음",
                $"about {(int)(seconds / 3600)} h {(int)(seconds % 3600 / 60)} min left"
            );

        // ---------------- setup 1: where ----------------
        public static string SetupTitle => S("모두의 자막 설정", "DeskCaption setup");
        public static string WhereTitle => S("어디에서 자막을 만들까요?", "Where should captions be made?");
        public static string WhereSub => S("나중에 설정에서 바꿀 수 있습니다", "You can change this later in Settings");
        public static string WhereLocal => S("이 PC에서", "On this PC");

        public static string WhereLocalText(string size) =>
            S(
                $"소리와 자막이 이 PC를 벗어나지 않습니다. 처음 한 번 모델 {size}를 내려받습니다.",
                $"Sound and captions stay on this PC. Models ({size}) are downloaded once."
            );

        public static string WhereLocalImpossible(string why) => S("이 PC에서는 쓸 수 없습니다: ", "Not available on this PC: ") + why;

        public static string NoMemory => S("메모리가 부족합니다", "not enough memory");
        public static string Need64Bit => S("64비트 Windows 10 이상이 필요합니다", "64-bit Windows 10 or later is required");

        /// Why a set of models does not suit this PC (Suggestion.Why).
        public static string WhyNot(string reason) =>
            reason == "graphics"
                ? S("메모리가 11 GB 이상인 그래픽 카드에 맞습니다", "Made for a graphics card with 11 GB of memory or more")
            : reason == "processor" ? S("CPU 코어가 적어 자막이 늦을 수 있습니다", "Captions may lag: this processor has few cores")
            : S("메모리가 적어 자막이 늦을 수 있습니다", "Captions may lag: this PC has little memory");

        public static string WhereApi => S("내 API 키로", "With my API key");
        public static string WhereApiText =>
            S(
                "내려받을 것 없이 바로 시작합니다. 고른 서비스로 말소리를 보내며, 요금이 듭니다.",
                "Nothing to download. Speech is sent to the service you choose, and that service bills you."
            );
        public static string HaveInvite => S("팀 서버의 초대 코드가 있습니다", "I have an invite to a team server");
        public static string WhereTeam => S("우리 팀 서버로", "On my team's server");
        public static string WhereTeamText =>
            S(
                "소리를 우리 조직의 서버에 보냅니다. 관리자에게 받은 초대 코드가 필요합니다.",
                "Sound is sent to your organization's server. You need an invite code from your administrator."
            );
        public static string RecordingNotice =>
            S(
                "다른 사람의 대화를 자막으로 저장할 때는 동의가 필요할 수 있습니다",
                "Saving captions of other people's conversations may require their consent"
            );

        public static string LicenseNotice =>
            S(
                "개인 용도와 비영리 목적으로는 무료입니다. 회사 업무에 쓰려면 상업용 라이선스가 필요합니다",
                "Free for personal and other noncommercial use. Use for a business needs a commercial license"
            );
        public static string LicenseAccept => S("계속하면 라이선스에 동의한 것으로 봅니다", "By continuing you accept the license");
        public static string ReadLicense => S("라이선스 읽기", "Read the license");

        // ---------------- setup 2: models on this PC ----------------
        public static string ModelsTitle => S("이 PC에 맞는 모델을 골랐습니다", "These models fit this PC");

        public static string ThisPcIs(string what, long memoryGb) =>
            S($"이 PC: {what}, 메모리 {memoryGb} GB", $"This PC: {what}, {memoryGb} GB memory");

        public static string Speech => S("받아쓰기", "Speech recognition");
        public static string Translation => S("번역", "Translation");
        public static string MoreAccurate => S("더 정확", "More accurate");
        public static string RecommendedText => S("속도와 정확도의 균형이 좋습니다", "Good balance of speed and accuracy");
        public static string MoreAccurateText => S("오류가 적지만 느립니다", "Fewer mistakes, but slower");
        public static string TranslateToo => S("번역도 함께 보기", "Also show a translation");
        public static string TranslateInto => S("번역할 언어", "Translate into");

        public static string DownloadTotal(string size, string drive, string free) =>
            S($"내려받을 크기 {size}. {drive} 남은 공간 {free}", $"{size} to download. {free} free on {drive}");

        public static string Synced =>
            S(
                "OneDrive로 동기화하는 폴더입니다. 모델 파일도 함께 올라갑니다. 다른 폴더를 권합니다.",
                "This folder is synced by OneDrive, so the models would be uploaded. Another folder is better."
            );
        public static string Metered =>
            S("데이터 통신으로 연결되어 있어 요금이 나올 수 있습니다", "You are on a metered connection, so the download may cost you");
        public static string ImportNothing =>
            S(
                "맞는 모델 파일이 없습니다. 이름이 아니라 내용으로 확인합니다",
                "None of these files is one of the models. They are recognized by content, not by name"
            );
        public static string Importing => S("파일을 확인하고 복사하는 중", "Checking and copying the files");
        public static string DownloadList => S("받을 파일 주소 복사", "Copy the download addresses");
        public static string NothingToDownload => S("필요한 파일이 이미 있습니다", "Everything needed is already here");
        public static string ChangeFolder => S("저장 위치 바꾸기", "Change folder");
        public static string UseMyFiles => S("받아 둔 파일로 설치", "Install from files I have");

        public static string MoveQuestion(string size, string folder) =>
            S(
                $"모델 파일 {size}를 이 폴더로 옮깁니다. 옮기는 동안 자막이 멈춥니다.\n{folder}",
                $"The model files ({size}) will be moved to this folder. Captions stop meanwhile.\n{folder}"
            );

        public static string MovingModels => S("모델 파일을 옮기는 중", "Moving the model files");
        public static string Download => S("내려받기", "Download");
        public static string ModelLicenses => S("모델 라이선스", "Model licenses");

        // ---------------- setup 2: API key ----------------
        public static string ApiTitle => S("API 키를 넣어 주세요", "Add your API key");
        public static string Service => S("서비스", "Service");
        public static string ApiKey => S("API 키", "API key");
        public static string GetKey => S("키 만드는 페이지 열기", "Get a key");
        public static string ServerAddress => S("서버 주소", "Server address");
        public static string Model => S("모델", "Model");
        public static string ModelName => S("모델 이름", "Model name");
        public static string TranslationModel => S("번역 모델 이름", "Translation model");
        public static string ModelNameEmpty => S("이 서비스에는 모델 이름이 필요합니다", "This service needs the name of a model");
        public static string ApiTranslate => S("번역도 이 서비스로 하기", "Also translate with this service");

        public static string ApiNote(string service) =>
            S(
                $"말소리가 나는 동안 그 소리만 보냅니다. 받는 곳: {service}. 키는 암호화해 이 PC에만 저장합니다.",
                $"Only sound with speech in it is sent, to {service}. Your key is encrypted and stored only on this PC."
            );

        public static string CheckAndContinue => S("확인하고 계속", "Check and continue");
        public static string Checking => S("확인하는 중", "Checking");
        public static string ShowKey => S("키 보기", "Show the key");

        public static string PricePerHour(string usd, string date) =>
            S($"받아쓰기 1시간에 약 {usd}달러 ({date} 공개 가격)", $"About ${usd} per hour of speech (list price on {date})");

        public static string ProviderNote(string id) =>
            id == "groq_free" ? S("무료 등급은 하루 사용량이 정해져 있습니다", "The free tier has a daily limit")
            : id == "gemini_free"
                ? S(
                    "무료 등급에서 보낸 글은 Google이 제품 개선에 쓸 수 있습니다",
                    "Google may use text sent on the free tier to improve its products"
                )
            : "";

        /// The service, with its address when the name alone does not say where it is: Ollama may run on another PC.
        public static string ProviderName(Config.ServiceChoice c)
        {
            string host = Uri.TryCreate(c.BaseUrl, UriKind.Absolute, out var u) ? u.Host : "";
            if (c.Provider == Services.Providers.Custom)
                return host.Length > 0 ? host : OtherService;
            var p = Services.Providers.Get(c.Provider);
            return p == null ? ""
                : p.OnThisPc && Services.Providers.Leaves(c) ? $"{p.Name} ({host})"
                : p.Name;
        }

        public static string OtherService => S("직접 입력 (OpenAI 호환)", "Other (OpenAI compatible)");
        public static string KeyEmpty => S("키를 넣어 주세요", "Enter your key");

        // ---------------- setup 2: team server ----------------
        public static string TeamTitle => S("팀 서버에 연결", "Connect to your team's server");
        public static string TeamPaste =>
            S(
                "관리자에게 받은 초대 코드를 붙여 넣으세요. 'DESKCAPTION1-'로 시작합니다.",
                "Paste the invite code from your administrator. It starts with DESKCAPTION1-."
            );
        public static string TeamOpenFile => S("파일에서 열기", "Open from a file");

        public static string TeamFound(string server) => S("서버: ", "Server: ") + server;

        public static string TeamBadCode =>
            S(
                "초대 코드가 아니거나 일부가 빠졌습니다. 코드 전체를 다시 복사해 주세요.",
                "This is not a complete invite code. Copy the whole code again."
            );

        public static string ServerName(Config.TeamServer t) => string.IsNullOrEmpty(t.Name) ? t.Host : $"{t.Name} ({t.Host})";

        public static string TeamNote =>
            S(
                "소리는 이 서버에만 보냅니다. 앱의 새 버전도 이 서버에서 받으므로, 믿을 수 있는 사람이 준 코드만 쓰세요.",
                "Sound is sent only to this server. New versions of the app also come from it, so use only codes from people you trust."
            );
        public static string TeamAnyway => S("그래도 저장하고 계속", "Save and continue anyway");
        public static string TeamNoAnswer =>
            S(
                "서버가 응답하지 않습니다. 회사 네트워크에 연결되어 있는지 확인하세요",
                "The server does not answer. Check that you are on your organization's network"
            );
        public static string Connect => S("연결", "Connect");

        // ---------------- setup 3: download ----------------
        public static string DownloadTitle => S("모델을 내려받는 중입니다", "Downloading the models");
        public static string DownloadSub =>
            S(
                "받아쓰기 모델만 있으면 시작할 수 있습니다. 번역 모델은 뒤에서 계속 받습니다.",
                "You can start as soon as the speech model is ready. The translation model keeps downloading."
            );
        public static string DownloadSubSpeechOnly =>
            S("다 받으면 인터넷 없이도 쓸 수 있습니다", "Once downloaded, captions work without internet");

        public static string Progress(string done, string total, string speed, string left) =>
            S($"{total} 중 {done}, 초당 {speed}, {left}", $"{done} of {total}, {speed}/s, {left}");

        public static string ProgressStart(string total) => S($"{total} 받기 시작", $"Starting, {total}");

        public static string Waiting => S("받아쓰기 다음에 시작합니다", "Starts after speech recognition");
        public static string Verifying => S("파일을 확인하는 중", "Checking the file");
        public static string Unpacking => S("압축을 푸는 중", "Unpacking");
        public static string ReadyText => S("준비됨", "Ready");
        public static string PauseDownload => S("일시 중지", "Pause");
        public static string ResumeDownload => S("이어받기", "Resume");

        public static string PausedDownload(string done) =>
            S($"멈춰 있음. 받은 {done}는 그대로 있습니다", $"Paused. The {done} you have is kept");

        public static string Retrying(string done) =>
            S("연결이 끊겨 다시 시도하는 중", "Connection lost, trying again")
            + (done.Length == 0 ? "" : S($". 받은 {done}는 그대로 있습니다", $". The {done} you have is kept"));

        public static string UseApiInstead => S("내 API 키로 바꾸기", "Use my API key instead");

        // ---------------- setup 4: check ----------------
        public static string CheckTitle => S("자막이 잘 나오는지 봅니다", "Let's check that captions work");
        public static string CheckSub =>
            S(
                "짧은 시험 음성으로 받아쓰기를 확인합니다. 소리는 나지 않습니다.",
                "A short test recording is captioned. You will not hear it."
            );
        public static string CheckLoading =>
            S("모델을 불러오는 중. 처음에는 1분쯤 걸릴 수 있습니다", "Loading the model. The first time can take a minute");
        public static string CheckOk => S("잘 됩니다", "It works");

        public static string CheckSpeech(double length, double seconds) =>
            S($"{length:0}초 길이의 말을 {seconds:0.0}초 만에 받아썼습니다", $"{length:0} s of speech took {seconds:0.0} s");

        public static string CheckTranslation(double seconds) =>
            S($"한 문장을 {seconds:0.0}초 만에 번역했습니다", $"One sentence took {seconds:0.0} s to translate");

        public static string CheckSlow =>
            S("이 PC에서는 말을 따라가지 못해 자막이 늦습니다", "This PC cannot keep up with speech, so captions will be late");
        public static string CheckTranslationSlow =>
            S("이 PC에서는 번역이 말보다 늦습니다", "Translation is slower than speech on this PC");

        public static string RunsOn(string device) => S("실행 장치: ", "Runs on: ") + device;

        public static string Install => S("설치", "Install");
        public static string InstallingRuntime => S("Windows 구성 요소를 설치하는 중", "Installing the Windows component");
        public static string RuntimeNote =>
            S(
                "Microsoft 서명이 있는 설치 프로그램을 microsoft.com에서 받아 실행합니다. Windows가 관리자 권한을 묻습니다.",
                "Downloads Microsoft's signed installer from microsoft.com and runs it. Windows asks for permission."
            );
        public static string UseFasterModel => S("더 빠른 모델 쓰기", "Use a faster model");
        public static string StartCaptions => S("자막 시작", "Start captions");
        public static string Skip => S("건너뛰기", "Skip");

        // ---------------- caption window: status ----------------
        public static string Empty => S("이 PC에서 말소리가 나면 여기에 자막이 나옵니다", "Captions appear here when this PC plays speech");
        public static string Starting => S("준비 중", "Starting");
        public static string Connecting => S("서버에 연결하는 중", "Connecting to the server");
        public static string Reconnecting => S("연결이 끊겨 다시 연결하는 중", "Connection lost. Reconnecting");
        public static string Listening => S("듣는 중", "Listening");
        public static string Paused => S("멈춰 있음", "Paused");
        public static string LoadingSpeech => S("받아쓰기 모델을 불러오는 중", "Loading the speech model");
        public static string LoadingTranslation => S("번역 모델을 불러오는 중", "Loading the translation model");

        public static string DownloadingSpeech(int percent) =>
            S($"받아쓰기 모델 내려받는 중 {percent}%", $"Downloading the speech model {percent}%");

        public static string DownloadingTranslation(int percent) =>
            S($"번역 모델 내려받는 중 {percent}%", $"Downloading the translation model {percent}%");

        public static string Slow(bool thisPc) =>
            thisPc
                ? S("PC가 말을 따라가지 못해 문장이 끝난 뒤에만 보여 줍니다", "This PC is falling behind. Showing finished sentences only")
                : S("응답이 늦어 문장이 끝난 뒤에만 보여 줍니다", "Answers are slow. Showing finished sentences only");

        public static string Skipped(bool thisPc) =>
            thisPc
                ? S("PC가 말을 따라가지 못해 일부 문장을 건너뛰었습니다", "This PC fell behind. Some sentences were skipped")
                : S("응답이 늦어 일부 문장을 건너뛰었습니다", "Answers were slow. Some sentences were skipped");

        public static string TranslationSkipped =>
            S("번역이 밀려 일부 문장은 원문만 보여 줍니다", "Translation fell behind. Some sentences stay without one");
        public static string BadgeLocal => S("이 PC", "This PC");

        public static string BadgeApi(string service) => "API: " + service;

        public static string BadgeTeam => S("팀 서버", "Team server");
        public static string BadgeMixed => S("이 PC + 번역 API", "This PC + translation API");
        public static string BadgeLocalTip => S("소리와 자막이 이 PC를 벗어나지 않습니다", "Sound and captions stay on this PC");

        public static string BadgeApiTip(string service, string textTo) =>
            S("말소리를 보내는 곳: ", "Speech is sent to: ")
            + service
            + (textTo == null ? "" : S("\n번역할 글을 보내는 곳: ", "\nText to translate is sent to: ") + textTo);

        public static string BadgeApiTextTip(string service) =>
            S("소리는 이 PC에서 처리하고, 번역할 글만 보내는 곳: ", "Sound stays on this PC. Text to translate is sent to: ") + service;

        public static string BadgeTeamTip(string server) => S("소리를 보내는 곳: ", "Sound is sent to: ") + server;

        /// One sentence for the cause; the action, if any, is a separate button (ActionFor in CaptionForm).
        public static string Error(string code, string detail)
        {
            switch (code)
            {
                case "auth":
                    return S(
                        "서버에서 이 초대 코드를 받지 않습니다. 관리자에게 새 코드를 받으세요",
                        "The server did not accept this invite code. Ask your administrator for a new one"
                    );
                case "busy":
                    return S(
                        "서버 사용자가 많습니다. 자리가 나면 자동으로 연결합니다",
                        "The server is full. You will be connected when a place is free"
                    );
                case "translate":
                    return S("번역이 되지 않아 원문만 표시합니다", "Translation is not working. Showing the original only");
                case "key_rejected":
                    return S("서비스에서 이 API 키를 받지 않습니다", "The service did not accept this API key");
                case "no_credit":
                    return S("서비스의 사용 한도를 다 썼습니다", "Your quota at the service is used up");
                case "rate_limited":
                    return S("요청이 많아 잠시 기다립니다", "Too many requests. Waiting a moment");
                case "model_not_found":
                    return S("서비스에 이 모델이 없습니다", "The service does not have this model");
                case "offline":
                    return S("서비스에 연결할 수 없습니다", "Cannot reach the service");
                case "service_down":
                    return S("서비스가 응답하지 않습니다", "The service is not responding");
                case "tls_blocked":
                    return S(
                        "보안 연결을 확인할 수 없습니다. 회사 네트워크라면 관리자에게 문의하세요",
                        "The secure connection could not be verified. On a company network, ask your administrator"
                    );
                case "model_missing":
                    return S("모델 파일이 없거나 손상되었습니다", "The model files are missing or damaged");
                case "model_failed":
                    return S("모델을 실행하지 못했습니다", "The model could not run");
                case "out_of_memory":
                    return S("메모리가 부족해 모델을 실행하지 못했습니다", "Not enough memory to run the model");
                case "runtime_blocked":
                    return S(
                        "Windows 보안이나 백신이 모델 프로그램을 막았습니다",
                        "Windows security or your antivirus blocked the model program"
                    );
                case "no_sound_device":
                    return S(
                        "스피커나 헤드셋이 없습니다. 연결하면 자동으로 시작합니다",
                        "No speaker or headset found. Captions start when you connect one"
                    );
                case "muted":
                    return S("PC 소리가 꺼져 있어 자막을 만들 수 없습니다", "This PC is muted, so there is nothing to caption");
                case "not_allowed":
                    return S(
                        "이 키로는 이 기능을 쓸 수 없습니다. 서비스에서 키의 권한을 확인하세요",
                        "This key may not use this feature. Check its permissions at the service"
                    );
                case "rejected":
                    return S(
                        "서비스에서 요청을 받지 않습니다. 모델 이름을 확인하세요",
                        "The service refused the request. Check the model name"
                    );
                case "address_wrong":
                    return S(
                        "이 주소에서는 받아쓰기나 번역이 되지 않습니다. 주소를 확인하세요",
                        "This address offers no speech or translation service. Check the address"
                    );
                case "address_invalid":
                    return S(
                        "주소가 올바르지 않습니다. 예: http://localhost:1234/v1",
                        "This is not a valid address. Example: http://localhost:1234/v1"
                    );
                case "address_not_secure":
                    return S("인터넷 주소는 https:// 로 시작해야 합니다", "Addresses on the internet must start with https://");
                case "local_server_off":
                    return S(
                        "이 PC의 모델 서버가 꺼져 있습니다. Ollama나 LM Studio를 켜 주세요",
                        "The model server on this PC is not running. Start Ollama or LM Studio"
                    );
                case "runtime_missing":
                    return S(
                        "Windows 구성 요소가 하나 필요합니다(Microsoft Visual C++)",
                        "A Windows component is needed (Microsoft Visual C++)"
                    );
                case "runtime_removed":
                    return S(
                        "모델 프로그램 파일이 없거나 손상되었습니다. 백신이 지웠을 수 있습니다",
                        "Program files of the model are missing or damaged. Your antivirus may have removed them"
                    );
                case "disk_fat32":
                    return S(
                        "이 드라이브(FAT32)에는 4 GB가 넘는 파일을 저장할 수 없습니다",
                        "This drive (FAT32) cannot store files over 4 GB"
                    );
                case "folder_not_writable":
                    return S("이 폴더에는 저장할 수 없습니다", "This folder cannot be written to");
                case "download_busy":
                    return S("먼저 연 모두의 자막이 같은 파일을 받고 있습니다", "Another DeskCaption is downloading the same file");
                case "too_slow":
                    return S("이 PC에서는 모델이 너무 느립니다", "The model is too slow on this PC");
                case "wrong_result":
                    return S("모델이 잘못된 결과를 냈습니다", "The model gave a wrong result");
                case "disk_full":
                    return S("저장할 공간이 부족합니다", "Not enough disk space");
                case "download_blocked":
                    return S(
                        "이 네트워크에서 내려받기가 막혀 있습니다. 다른 곳에서 받은 파일을 쓸 수 있습니다",
                        "This network blocks the download. You can use files downloaded elsewhere"
                    );
                case "download_damaged":
                    return S("받은 파일이 원본과 달라 지웠습니다", "The downloaded file did not match the original and was removed");
                case "proxy_login":
                    return S("프록시 로그인이 필요합니다", "Your proxy asks you to sign in");
                default:
                    return string.IsNullOrEmpty(detail) ? S("문제가 생겼습니다", "Something went wrong") : detail;
            }
        }

        public static string WillRetry(string error) => error + S(". 자동으로 다시 시도합니다", ". Trying again automatically");

        public static string OpenSoundSettings => S("소리 설정 열기", "Open sound settings");
        public static string OpenSettings => S("설정 열기", "Open settings");
        public static string DownloadAgain => S("다시 내려받기", "Download again");
        public static string RunSetup => S("다시 설정", "Set up again");

        // ---------------- caption window: controls ----------------
        public static string Pause => S("멈춤", "Pause");
        public static string Resume => S("시작", "Resume");
        public static string PauseTip => S("자막 멈추기 / 다시 시작 (Space)", "Pause or resume captions (Space)");
        public static string Save => S("저장", "Save");

        /// folder: name of the chosen one, "" = Documents.
        public static string SaveTip(string folder) =>
            S("지금까지 자막을 저장 (Ctrl+S). 폴더: ", "Save the captions so far (Ctrl+S). Folder: ")
            + (folder.Length > 0 ? folder : S("문서", "Documents"));

        public static string Smaller => S("가−", "A−");
        public static string Bigger => S("가+", "A+");
        public static string SmallerTip => S("글자 작게 (Ctrl+−)", "Smaller text (Ctrl+−)");
        public static string BiggerTip => S("글자 크게 (Ctrl++)", "Larger text (Ctrl++)");

        public static string Opacity(int percent) => OpacityName + $" {percent}%";

        public static string OpacityName => S("불투명도", "Opacity");
        public static string TranslationShow => S("번역 켜기", "Translate");
        public static string TranslationHide => S("번역 끄기", "Hide translation");
        public static string TranslationShowTip =>
            S("원문 아래에 번역을 같이 보입니다 (Ctrl+T)", "Show the translation under each sentence (Ctrl+T)");
        public static string TranslationHideTip => S("원문만 보입니다 (Ctrl+T)", "Show the original only (Ctrl+T)");
        public static string TranslationOn => S("번역 켜짐", "Translation on");
        public static string TranslationOff => S("번역 꺼짐", "Translation off");
        public static string SettingsTip => S("설정 (Ctrl+,)", "Settings (Ctrl+,)");
        public static string Minimize => S("최소화", "Minimize");
        public static string Latest => S("▼ 최신 자막", "▼ Latest");
        public static string CaptionsRegion => S("자막", "Captions");
        public static string Copy => S("복사", "Copy");
        public static string SaveAs => S("다른 이름으로 저장…", "Save as…");
        public static string LargerText => S("글자 크게", "Larger text");
        public static string SmallerText => S("글자 작게", "Smaller text");

        public static string UnsavedQuestion(int n) =>
            S($"저장하지 않은 자막이 {n}문장 있습니다. 저장할까요?", $"{n} captions are not saved. Save them?");

        public static string SelectAll => S("모두 선택", "Select all");
        public static string Copied => S("복사했습니다", "Copied");
        public static string TranscriptPrefix => S("자막", "Captions");

        public static string Saved(string file) => S("저장했습니다: ", "Saved: ") + file;

        public static string SaveFailed(string why) => S("저장하지 못했습니다: ", "Could not save: ") + why;

        public static string NothingToSave => S("저장할 자막이 없습니다", "There are no captions to save");
        public static string OpenFolder => S("폴더 열기", "Open folder");

        /// from: the team server that offers it, "" = the project's own releases.
        public static string UpdateAvailable(string v, string from) =>
            S("새 버전이 있습니다: ", "New version available: ")
            + v
            + (from.Length == 0 ? "" : S($" (주는 곳: {from})", $" (from {from})"));

        public static string Update => S("업데이트", "Update");
        public static string Updating => S("업데이트를 받는 중", "Downloading the update");
        public static string UpdateFailed =>
            S("업데이트하지 못했습니다. 지금 버전을 계속 씁니다", "The update failed. You can keep using this version");

        // ---------------- settings ----------------
        public static string Settings => S("설정", "Settings");
        public static string PageGeneral => S("일반", "General");
        public static string PageCaptions => S("자막", "Captions");
        public static string PageSound => S("소리", "Sound");
        public static string PageEngine => S("받아쓰기와 번역", "Speech and translation");
        public static string PageAbout => S("정보", "About");
        public static string StartWithWindows => S("Windows를 시작할 때 실행", "Start with Windows");
        public static string HideFromCapture =>
            S("화면 공유와 녹화에서 자막 창 숨기기", "Hide the caption window from screen sharing and recording");
        public static string HideFromCaptureNote =>
            S(
                "보안 기능은 아닙니다. 화면을 사진으로 찍는 것은 막지 못합니다.",
                "Not a security feature. It cannot stop a photo of the screen."
            );
        public static string HideFromCaptureFailed =>
            S("이 PC에서는 숨길 수 없습니다. 자막 창이 상대방에게 보입니다.", "This PC cannot hide the window. Others will see it.");
        public static string CheckUpdates => S("새 버전 확인", "Check for new versions");

        public static string CheckUpdatesNote(string from, bool everyStart) =>
            (
                everyStart
                    ? S("켤 때마다 확인합니다. 접속하는 곳: ", "Checked at every start. Contacts: ")
                    : S("켤 때 하루에 한 번 확인합니다. 접속하는 곳: ", "Checked at most once a day, on start. Contacts: ")
            ) + from;

        public static string NoUpdates => S("이 빌드에는 업데이트 주소가 없습니다", "This build has no update address");

        public static string SoundFrom => S("소리를 받는 장치", "Listen to");
        public static string SoundAuto => S("자동: 지금 소리가 나는 장치", "Automatic: the device that is playing");

        public static string NotFound(string device) =>
            (device.Length > 0 ? device : S("골랐던 장치", "The device you chose")) + S(", 찾을 수 없음", ", not found");

        public static string SoundLevel => S("지금 소리 크기", "Current level");
        public static string SoundNote =>
            S("이 PC에서 나는 소리만 받습니다. 마이크는 쓰지 않습니다.", "Only sound this PC plays is used. The microphone is never used.");
        public static string Saving => S("저장", "Saving");
        public static string SaveTo => S("저장 폴더", "Folder");
        public static string SavedIsSynced =>
            S(
                "OneDrive로 동기화하는 폴더입니다. 저장한 자막도 함께 올라갑니다.",
                "This folder is synced by OneDrive, so saved captions are uploaded."
            );
        public static string Format => S("파일 형식", "File format");
        public static string FormatTxt => S("글 (txt)", "Text (txt)");
        public static string FormatSrt => S("영상 자막 (srt)", "Video subtitles (srt)");
        public static string FormatMd => S("회의록용 (md)", "Notes (Markdown)");
        public static string AskToSave => S("저장하지 않은 자막이 많으면 닫을 때 묻기", "Ask before closing with many unsaved captions");
        public static string TextSize => S("글자 크기", "Text size");
        public static string Preview => S("미리보기", "Preview");
        public static string PreviewText => S("The meeting starts at ten.", "The meeting starts at ten.");
        public static string PreviewTranslation => S("회의는 10시에 시작합니다.", "회의는 10시에 시작합니다.");
        public static string ShowTranslation => S("원문 아래에 번역 보기", "Show the translation under the original");
        public static string ResetWindow => S("창 위치와 크기 처음으로", "Reset window position and size");
        public static string WhereNow => S("자막을 만드는 곳", "Captions run on");
        public static string Change => S("바꾸기", "Change");
        public static string SpokenLanguage => S("들리는 언어", "Spoken language");
        public static string DetectLanguage => S("자동 감지", "Detect automatically");
        public static string Method => S("방법", "Method");
        public static string MethodLocal => S("이 PC", "This PC");
        public static string MethodNone => S("번역하지 않음", "No translation");
        public static string LiveText => S("말하는 도중에도 글자 보기", "Show text while someone is still speaking");
        public static string LiveTextNote =>
            S("API로 보내는 소리가 몇 배로 늘어 요금도 늘어납니다", "Sends several times more sound to the API, which costs more");
        public static string Performance => S("성능", "Performance");
        public static string RunOn => S("실행 장치", "Run on");
        public static string RunOnAuto => S("자동", "Automatic");
        public static string ModelFiles => S("모델 파일", "Model files");
        public static string NotDownloaded => S("받지 않음", "not downloaded");
        public static string DeleteOld => S("예전 버전 파일 지우기", "Delete files of older versions");

        public static string DeleteQuestion(string name) =>
            S("지울까요? 다시 쓰려면 새로 받아야 합니다.\n", "Delete this? You would have to download it again.\n") + name;

        public static string InUse =>
            S("지금 쓰는 모델입니다. 다른 모델로 바꾼 뒤 지울 수 있습니다.", "This model is in use. Switch to another one first.");
        public static string TestAgain => S("이 PC에서 다시 시험", "Test again on this PC");
        public static string Testing => S("시험하는 중. 1분쯤 걸립니다", "Testing. This takes about a minute");

        public static string Measured(string speech, string translation) =>
            S("시험 결과: ", "Test result: ") + speech + (translation.Length > 0 ? ", " + translation : "");

        public static string TimesRealTime(double x) =>
            Math.Round(x, 1) < 1 ? S("받아쓰기가 말보다 느림", "speech recognition is slower than speech")
            : Math.Round(x, 1) == 1 ? S("받아쓰기가 말과 같은 빠르기", "speech recognition is as fast as speech")
            : S($"받아쓰기는 말보다 {x:0.#}배 빠름", $"speech recognition is {x:0.#} times faster than speech");

        public static string Delete => S("지우기", "Delete");
        public static string Apply => S("적용", "Apply");
        public static string Applied => S("적용했습니다", "Applied");
        public static string DropDraft =>
            S("바꾼 내용을 아직 적용하지 않았습니다. 버릴까요?", "Your changes are not applied yet. Discard them?");

        public static string TranslateWithApi(string service) =>
            S(
                $"번역할 문장을 외부 서비스로 보내게 됩니다. 받는 곳: {service}. 바꿀까요?",
                $"Sentences will be sent to {service} for translation. Switch?"
            );

        public static string SwitchToApi(string service) =>
            S($"말소리를 외부 서비스로 보내게 됩니다. 받는 곳: {service}. 바꿀까요?", $"Speech will be sent to {service}. Switch?");

        public static string UsageThisMonth(string service, Services.Usage.Month m)
        {
            string hours = (m.SpeechSeconds / 3600).ToString("0.0", CultureInfo.InvariantCulture),
                characters = m.Characters.ToString("N0", CultureInfo.InvariantCulture),
                usd = m.Usd.ToString("0.00", CultureInfo.InvariantCulture);
            return S($"이번 달 {service}: ", $"{service} this month: ")
                + (m.SpeechSeconds > 0 ? S($"말소리 {hours}시간, ", $"{hours} h of speech, ") : "")
                + (m.Characters > 0 ? S($"번역 {characters}자, ", $"{characters} characters translated, ") : "")
                + (
                    !m.Incomplete ? S($"약 {usd}달러", $"about ${usd}")
                    : m.Usd >= 0.005 ? S($"{usd}달러 이상", $"more than ${usd}")
                    : S("요금은 서비스에서 확인하세요", "see the service for the cost")
                );
        }

        public static string UsageNote =>
            S(
                "이 PC의 사용량에 공개 단가를 곱한 추정치입니다. 실제 요금은 서비스에서 확인하세요.",
                "Estimated from the use on this PC at list prices. The service has the real bill."
            );

        public static string SpeechDownloadQuestion(string size) =>
            S(
                $"이 모델은 먼저 내려받아야 합니다({size}). 다 받을 때까지 자막이 나오지 않습니다. 바꿀까요?",
                $"This model has to be downloaded first ({size}). There are no captions until it is here. Switch?"
            );

        public static string TranslationDownloadQuestion(string size) =>
            S(
                $"번역 모델을 내려받습니다({size}). 받는 동안에도 자막은 나옵니다. 받을까요?",
                $"The translation model has to be downloaded first ({size}). Captions go on meanwhile. Download it?"
            );

        public static string AiNotice =>
            S("자막과 번역은 AI가 만들며 틀릴 수 있습니다", "Captions and translations are made by AI and can be wrong");
        public static string UninstallConfirm =>
            S(
                "모두의 자막을 제거할까요?\n설정과 내려받은 모델도 함께 지웁니다. 저장한 자막은 그대로 있습니다.",
                "Remove DeskCaption?\nIts settings and downloaded models are deleted too. Saved captions stay."
            );
        public static string UninstallBusy =>
            S(
                "모두의 자막이 답을 기다리고 있어 닫히지 않습니다. 그 창에서 먼저 답한 뒤 다시 제거해 주세요.",
                "DeskCaption is waiting for an answer and does not close. Answer it first, then uninstall again."
            );

        public static string UninstallNoDrive(string folder) =>
            S(
                "이 드라이브가 연결되어 있지 않아 모델 파일이 남아 있습니다: ",
                "This drive is not connected, so its model files are still there: "
            ) + folder;

        public static string UninstallDone => S("제거했습니다", "DeskCaption has been removed");

        public static string UninstallPartly(string folder, string why) =>
            S("일부 파일을 지우지 못했습니다. 직접 지울 수 있습니다: ", "Some files could not be deleted. You can delete them yourself: ")
            + folder
            + "\n"
            + why;

        public static string Version => S("버전", "Version");
        public static string Licenses => S("라이선스", "Licenses");
        public static string OpenLogs => S("로그 폴더 열기", "Open the log folder");
        public static string Troubleshooting => S("문제 해결", "Troubleshooting");
        public static string CopyDiagnostics => S("진단 정보 복사", "Copy diagnostic details");
        public static string CopyDiagnosticsNote =>
            S("자막 내용, 키, 사용자와 PC 이름은 들어가지 않습니다", "Contains no captions, keys, user or PC names");
        public static string WhatLeaves => S("이 PC에서 나가는 것", "What leaves this PC");
        public static string LeavesLocal =>
            S(
                "소리와 자막은 나가지 않습니다. 모델을 내려받을 때와 새 버전을 확인할 때만 인터넷에 접속합니다.",
                "No sound and no captions. The internet is used only to download models and to check for new versions."
            );

        public static string LeavesApiSpeech(string service) => S("말소리가 난 부분의 소리 → ", "Sound with speech in it → ") + service;

        public static string LeavesApiText(string service) => S("번역할 글 → ", "Text to translate → ") + service;

        public static string LeavesTeam(string server) => S("소리, PC 이름, 앱 버전 → ", "Sound, PC name, app version → ") + server;

        public static string ResetAll => S("모두 지우고 처음부터 설정", "Erase everything and set up again");
        public static string ResetAllConfirm =>
            S(
                "설정과 저장된 키를 지우고 처음부터 다시 설정합니다. 모델 파일과 저장한 자막은 그대로 있습니다. 계속할까요?",
                "This erases the settings and saved keys and starts setup again. Model files and saved captions stay. Continue?"
            );
    }
}
