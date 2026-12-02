using System.Globalization;

namespace AutoMic
{
    internal sealed class LocalText
    {
        internal const string Russian = "ru";
        internal const string English = "en";
        private readonly string russian;
        private readonly string english;

        internal LocalText(string russian, string english)
        {
            this.russian = russian;
            this.english = english;
        }

        internal string In(string language)
        {
            return language == English ? english : russian;
        }

        internal LocalText Format(params object[] arguments)
        {
            return new LocalText(
                string.Format(CultureInfo.InvariantCulture, russian, arguments),
                string.Format(CultureInfo.InvariantCulture, english, arguments));
        }
    }

    internal static class Texts
    {
        internal static readonly LocalText AlreadyRunning = new LocalText(
            "AutoMic уже запущен. Его можно открыть через значок в трее.",
            "AutoMic is already running. Open it from the system tray.");

        internal static readonly LocalText Language = new LocalText("Язык", "Language");
        internal static readonly LocalText Mode = new LocalText("Режим вывода", "Output mode");
        internal static readonly LocalText WindowsMode = new LocalText("Микрофон Windows", "Windows default microphone");
        internal static readonly LocalText VirtualMode = new LocalText("Виртуальный кабель", "Virtual cable");
        internal static readonly LocalText Inputs = new LocalText("Микрофоны для автоматического выбора", "Microphones for automatic switching");
        internal static readonly LocalText Cable = new LocalText("Устройство воспроизведения виртуального кабеля", "Virtual cable playback device");
        internal static readonly LocalText MuteBehavior = new LocalText("Когда выбранный микрофон сообщает о mute", "When a selected microphone reports mute");
        internal static readonly LocalText SwitchOnMute = new LocalText("Перейти на другой микрофон", "Switch to another microphone");
        internal static readonly LocalText SilenceOnMute = new LocalText("Заглушить выход AutoMic", "Mute AutoMic output");
        internal static readonly LocalText WindowsHint = new LocalText(
            "Windows меняет основной вход. Открытая игра может сохранить ранее выбранный микрофон.",
            "AutoMic changes the Windows default input. A game that's already open may keep using its previous microphone.");
        internal static readonly LocalText VirtualHint = new LocalText(
            "Для VB-CABLE выбери здесь CABLE Input, а в Windows или игре — CABLE Output как микрофон.",
            "For VB-CABLE, choose CABLE Input here and select CABLE Output as the microphone in Windows or in the game.");

        internal static readonly LocalText Settings = new LocalText("Настройки", "Settings");
        internal static readonly LocalText Save = new LocalText("Сохранить настройки", "Save settings");
        internal static readonly LocalText StartWithWindows = new LocalText("Запускать вместе с Windows", "Start with Windows");
        internal static readonly LocalText Refresh = new LocalText("Обновить список", "Refresh devices");
        internal static readonly LocalText Exit = new LocalText("Выход", "Exit");
        internal static readonly LocalText Start = new LocalText("Запустить", "Start");
        internal static readonly LocalText Stop = new LocalText("Остановить", "Stop");
        internal static readonly LocalText Mute = new LocalText("Заглушить выход", "Mute output");
        internal static readonly LocalText Unmute = new LocalText("Включить выход", "Unmute output");

        internal static readonly LocalText SettingsSaved = new LocalText("Настройки сохранены.", "Settings saved.");
        internal static readonly LocalText ReadSettingsFailed = new LocalText("Не удалось прочитать настройки. {0}", "Couldn't read settings. {0}");
        internal static readonly LocalText SaveSettingsFailed = new LocalText("Не удалось сохранить настройки. {0}", "Couldn't save settings. {0}");
        internal static readonly LocalText ReadStartupFailed = new LocalText("Не удалось проверить автозапуск. {0}", "Couldn't check Windows startup. {0}");
        internal static readonly LocalText SaveStartupFailed = new LocalText("Не удалось изменить автозапуск. {0}", "Couldn't change Windows startup. {0}");
        internal static readonly LocalText ListDevicesFailed = new LocalText("Не удалось получить список устройств. {0}", "Couldn't list audio devices. {0}");
        internal static readonly LocalText DisconnectedInput = new LocalText("Отключённый микрофон", "Disconnected microphone");
        internal static readonly LocalText DisconnectedOutput = new LocalText("Отключённый виртуальный выход", "Disconnected virtual output");
        internal static readonly LocalText InputRequired = new LocalText("Выбери хотя бы один микрофон.", "Select at least one microphone.");
        internal static readonly LocalText InputLimit = new LocalText("Можно выбрать до {0} микрофонов.", "You can select up to {0} microphones.");
        internal static readonly LocalText CableRequired = new LocalText("Выбери устройство воспроизведения виртуального кабеля.", "Select a virtual cable playback device.");

        internal static readonly LocalText Source = new LocalText("Источник — {0}", "Source — {0}");
        internal static readonly LocalText NoSource = new LocalText("Источник не выбран", "No source selected");
        internal static readonly LocalText StoppedShort = new LocalText("остановлен", "stopped");
        internal static readonly LocalText MutedShort = new LocalText("выход заглушён", "output muted");
        internal static readonly LocalText WaitingShort = new LocalText("ожидаю микрофон", "waiting for a microphone");

        internal static readonly LocalText Connecting = new LocalText("Подключаю микрофоны…", "Connecting microphones…");
        internal static readonly LocalText AudioStopped = new LocalText("Аудио остановлено. {0}", "Audio stopped. {0}");
        internal static readonly LocalText SwitchingStopped = new LocalText("Автопереключение остановлено.", "Automatic switching stopped.");
        internal static readonly LocalText OpenInputFailed = new LocalText("Не удалось открыть {0}. {1}", "Couldn't open {0}. {1}");
        internal static readonly LocalText VirtualOutputUnavailable = new LocalText("Виртуальный выход недоступен. {0}", "Virtual output is unavailable. {0}");
        internal static readonly LocalText WindowsInputFailed = new LocalText("Windows не приняла выбранный вход. {0}", "Windows couldn't switch to the selected input. {0}");
        internal static readonly LocalText OutputMuted = new LocalText("Выход AutoMic заглушён.", "AutoMic output is muted.");
        internal static readonly LocalText WaitingForInput = new LocalText("Ожидаю доступный микрофон.", "Waiting for an available microphone.");
        internal static readonly LocalText RoutingToCable = new LocalText("Передаю звук в виртуальный кабель.", "Routing audio to the virtual cable.");
        internal static readonly LocalText SwitchingWindowsInput = new LocalText("Переключаю микрофон Windows.", "Switching the Windows microphone.");
    }
}
