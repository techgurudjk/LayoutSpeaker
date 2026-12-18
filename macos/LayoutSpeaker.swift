import Cocoa
import Carbon
import AVFoundation
import ApplicationServices

enum SilenceTimerMode: String {
    case fromLastKey = "from_last_key"
    case fromFirstKey = "from_first_key"
}

enum VoiceLanguageMode: String {
    case layoutLanguage = "layout_language"
    case systemLanguage = "system_language"
    case english = "english"
}

enum SpeechSpeed: String {
    case normal = "normal"
    case fast = "fast"
    case veryFast = "very_fast"

    var rate: Float {
        switch self {
        case .normal: return AVSpeechUtteranceDefaultSpeechRate
        case .fast: return min(AVSpeechUtteranceMaximumSpeechRate, AVSpeechUtteranceDefaultSpeechRate + 0.08)
        case .veryFast: return min(AVSpeechUtteranceMaximumSpeechRate, AVSpeechUtteranceDefaultSpeechRate + 0.16)
        }
    }
}

struct LayoutInfo {
    let id: String
    let languageCode: String
    let localizedName: String
    let badge: String
}

private func eventTapCallback(
    proxy: CGEventTapProxy,
    type: CGEventType,
    event: CGEvent,
    refcon: UnsafeMutableRawPointer?
) -> Unmanaged<CGEvent>? {
    guard let refcon = refcon else {
        return Unmanaged.passUnretained(event)
    }
    let delegate = Unmanaged<AppDelegate>.fromOpaque(refcon).takeUnretainedValue()

    if type == .tapDisabledByTimeout || type == .tapDisabledByUserInput {
        delegate.reenableTap()
        return Unmanaged.passUnretained(event)
    }

    if type == .keyDown {
        let isRepeat = event.getIntegerValueField(.keyboardEventAutorepeat) != 0
        delegate.handleKeyDown(isRepeat: isRepeat)
    }

    return Unmanaged.passUnretained(event)
}

final class AppDelegate: NSObject, NSApplicationDelegate {
    private let defaults = UserDefaults.standard
    private let synthesizer = AVSpeechSynthesizer()
    private let isRussianUI: Bool = (Locale.preferredLanguages.first ?? "en").lowercased().hasPrefix("ru")

    private var statusItem: NSStatusItem!
    private var eventTap: CFMachPort?
    private var runLoopSource: CFRunLoopSource?
    private var permissionRetryTimer: Timer?

    // Settings
    private var isEnabled: Bool = true
    private var silenceSeconds: Double = 10.0
    private var timerMode: SilenceTimerMode = .fromLastKey
    private var voiceLanguageMode: VoiceLanguageMode = .layoutLanguage
    private var announceOnLayoutSwitch: Bool = false
    private var speechSpeed: SpeechSpeed = .fast

    // Runtime state
    private var lastKeyTime: Date?
    private var mutedUntil: Date?
    private var lastKnownLayoutID: String = ""

    // Menu items
    private var statusInfoItem: NSMenuItem!
    private var toggleEnabledItem: NSMenuItem!
    private var modeLastKeyItem: NSMenuItem!
    private var modeFirstKeyItem: NSMenuItem!
    private var voiceModeLayoutItem: NSMenuItem!
    private var voiceModeSystemItem: NSMenuItem!
    private var voiceModeEnglishItem: NSMenuItem!
    private var announceSwitchItem: NSMenuItem!
    private var presetItems: [(Double, NSMenuItem)] = []
    private var customTimerItem: NSMenuItem!
    private var speedNormalItem: NSMenuItem!
    private var speedFastItem: NSMenuItem!
    private var speedVeryFastItem: NSMenuItem!

    private func tr(_ ru: String, _ en: String) -> String {
        return isRussianUI ? ru : en
    }

    func applicationDidFinishLaunching(_ notification: Notification) {
        loadSettings()
        setupStatusBar()
        observeLayoutChanges()
        updateMenuBarTitle()
        startEventTap(promptForPermission: true)
    }

    func applicationWillTerminate(_ notification: Notification) {
        permissionRetryTimer?.invalidate()
        if let source = runLoopSource {
            CFRunLoopRemoveSource(CFRunLoopGetMain(), source, .commonModes)
        }
        if let tap = eventTap {
            CGEvent.tapEnable(tap: tap, enable: false)
        }
    }

    // MARK: - Settings

    private func loadSettings() {
        if defaults.object(forKey: "silenceSeconds") != nil {
            silenceSeconds = max(1.0, defaults.double(forKey: "silenceSeconds"))
        }
        if let rawMode = defaults.string(forKey: "timerMode"),
           let mode = SilenceTimerMode(rawValue: rawMode) {
            timerMode = mode
        }
        if let rawVoiceMode = defaults.string(forKey: "voiceLanguageMode"),
           let vMode = VoiceLanguageMode(rawValue: rawVoiceMode) {
            voiceLanguageMode = vMode
        }
        if defaults.object(forKey: "announceOnLayoutSwitch") != nil {
            announceOnLayoutSwitch = defaults.bool(forKey: "announceOnLayoutSwitch")
        }
        if let rawSpeed = defaults.string(forKey: "speechSpeed"),
           let speed = SpeechSpeed(rawValue: rawSpeed) {
            speechSpeed = speed
        }
    }

    private func saveSettings() {
        defaults.set(silenceSeconds, forKey: "silenceSeconds")
        defaults.set(timerMode.rawValue, forKey: "timerMode")
        defaults.set(voiceLanguageMode.rawValue, forKey: "voiceLanguageMode")
        defaults.set(announceOnLayoutSwitch, forKey: "announceOnLayoutSwitch")
        defaults.set(speechSpeed.rawValue, forKey: "speechSpeed")
    }

    // MARK: - Status Bar UI

    private func setupStatusBar() {
        statusItem = NSStatusBar.system.statusItem(withLength: NSStatusItem.variableLength)
        let menu = NSMenu()

        statusInfoItem = NSMenuItem(
            title: tr("Статус: проверка прав...", "Status: checking permissions..."),
            action: nil,
            keyEquivalent: ""
        )
        statusInfoItem.isEnabled = false
        menu.addItem(statusInfoItem)

        toggleEnabledItem = NSMenuItem(
            title: tr("Пауза", "Pause"),
            action: #selector(toggleEnabled),
            keyEquivalent: "p"
        )
        toggleEnabledItem.target = self
        menu.addItem(toggleEnabledItem)

        let resetItem = NSMenuItem(
            title: tr("Сбросить таймер молчания", "Reset silence timer"),
            action: #selector(resetSilenceTimer),
            keyEquivalent: "r"
        )
        resetItem.target = self
        menu.addItem(resetItem)

        menu.addItem(.separator())

        // Silence timer submenu
        let timerMenu = NSMenu()
        let presets: [Double] = [3, 5, 10, 15, 30, 60, 120]
        for seconds in presets {
            let label: String
            if seconds < 60 {
                label = tr("\(Int(seconds)) сек", "\(Int(seconds)) sec")
            } else {
                label = tr("\(Int(seconds / 60)) мин", "\(Int(seconds / 60)) min")
            }
            let item = NSMenuItem(title: label, action: #selector(selectPresetTimer(_:)), keyEquivalent: "")
            item.target = self
            item.representedObject = seconds
            timerMenu.addItem(item)
            presetItems.append((seconds, item))
        }
        timerMenu.addItem(.separator())
        customTimerItem = NSMenuItem(
            title: tr("Задать вручную...", "Custom..."),
            action: #selector(promptCustomTimer),
            keyEquivalent: ""
        )
        customTimerItem.target = self
        timerMenu.addItem(customTimerItem)

        let timerRoot = NSMenuItem(title: tr("Таймер молчания", "Silence Timer"), action: nil, keyEquivalent: "")
        timerRoot.submenu = timerMenu
        menu.addItem(timerRoot)

        // Timer mode submenu
        let modeMenu = NSMenu()
        modeLastKeyItem = NSMenuItem(
            title: tr("От последнего нажатия (молчит, пока печатаешь)", "From last key (quiet while typing)"),
            action: #selector(selectModeLastKey),
            keyEquivalent: ""
        )
        modeLastKeyItem.target = self
        modeMenu.addItem(modeLastKeyItem)

        modeFirstKeyItem = NSMenuItem(
            title: tr("От первого нажатия (молчит ровно N секунд)", "From first key (quiet for N seconds)"),
            action: #selector(selectModeFirstKey),
            keyEquivalent: ""
        )
        modeFirstKeyItem.target = self
        modeMenu.addItem(modeFirstKeyItem)

        let modeRoot = NSMenuItem(title: tr("Режим таймера", "Timer Mode"), action: nil, keyEquivalent: "")
        modeRoot.submenu = modeMenu
        menu.addItem(modeRoot)

        // Voice language mode submenu
        let voiceMenu = NSMenu()
        voiceModeLayoutItem = NSMenuItem(
            title: tr("На языке раскладки (авто)", "Layout's own language (auto)"),
            action: #selector(selectVoiceModeLayout),
            keyEquivalent: ""
        )
        voiceModeLayoutItem.target = self
        voiceMenu.addItem(voiceModeLayoutItem)

        voiceModeSystemItem = NSMenuItem(
            title: tr("На языке системы macOS", "macOS system language"),
            action: #selector(selectVoiceModeSystem),
            keyEquivalent: ""
        )
        voiceModeSystemItem.target = self
        voiceMenu.addItem(voiceModeSystemItem)

        voiceModeEnglishItem = NSMenuItem(
            title: tr("Всегда на английском", "Always English"),
            action: #selector(selectVoiceModeEnglish),
            keyEquivalent: ""
        )
        voiceModeEnglishItem.target = self
        voiceMenu.addItem(voiceModeEnglishItem)

        let voiceRoot = NSMenuItem(title: tr("Язык озвучки", "Voice Language"), action: nil, keyEquivalent: "")
        voiceRoot.submenu = voiceMenu
        menu.addItem(voiceRoot)

        announceSwitchItem = NSMenuItem(
            title: tr("Озвучивать сразу при смене раскладки", "Speak immediately on layout switch"),
            action: #selector(toggleAnnounceOnSwitch),
            keyEquivalent: ""
        )
        announceSwitchItem.target = self
        menu.addItem(announceSwitchItem)

        // Speech speed submenu
        let speedMenu = NSMenu()
        speedNormalItem = NSMenuItem(title: tr("Обычная", "Normal"), action: #selector(selectSpeedNormal), keyEquivalent: "")
        speedNormalItem.target = self
        speedFastItem = NSMenuItem(title: tr("Быстрая", "Fast"), action: #selector(selectSpeedFast), keyEquivalent: "")
        speedFastItem.target = self
        speedVeryFastItem = NSMenuItem(title: tr("Очень быстрая", "Very Fast"), action: #selector(selectSpeedVeryFast), keyEquivalent: "")
        speedVeryFastItem.target = self
        speedMenu.addItem(speedNormalItem)
        speedMenu.addItem(speedFastItem)
        speedMenu.addItem(speedVeryFastItem)

        let speedRoot = NSMenuItem(title: tr("Скорость речи", "Speech Speed"), action: nil, keyEquivalent: "")
        speedRoot.submenu = speedMenu
        menu.addItem(speedRoot)

        menu.addItem(.separator())

        let testItem = NSMenuItem(title: tr("Проверить озвучку", "Test Speech"), action: #selector(testSpeech), keyEquivalent: "t")
        testItem.target = self
        menu.addItem(testItem)

        let openPermsItem = NSMenuItem(
            title: tr("Открыть настройки прав macOS...", "Open macOS Privacy Settings..."),
            action: #selector(openPrivacySettings),
            keyEquivalent: ""
        )
        openPermsItem.target = self
        menu.addItem(openPermsItem)

        menu.addItem(.separator())

        let quitItem = NSMenuItem(title: tr("Выход", "Quit"), action: #selector(quitApp), keyEquivalent: "q")
        quitItem.target = self
        menu.addItem(quitItem)

        statusItem.menu = menu
        refreshMenuState()
    }

    private func refreshMenuState() {
        toggleEnabledItem.title = isEnabled ? tr("Пауза", "Pause") : tr("Возобновить", "Resume")
        modeLastKeyItem.state = (timerMode == .fromLastKey) ? .on : .off
        modeFirstKeyItem.state = (timerMode == .fromFirstKey) ? .on : .off

        voiceModeLayoutItem.state = (voiceLanguageMode == .layoutLanguage) ? .on : .off
        voiceModeSystemItem.state = (voiceLanguageMode == .systemLanguage) ? .on : .off
        voiceModeEnglishItem.state = (voiceLanguageMode == .english) ? .on : .off

        announceSwitchItem.state = announceOnLayoutSwitch ? .on : .off

        var matchedPreset = false
        for (seconds, item) in presetItems {
            let match = abs(seconds - silenceSeconds) < 0.001
            item.state = match ? .on : .off
            if match { matchedPreset = true }
        }
        customTimerItem.state = matchedPreset ? .off : .on
        customTimerItem.title = matchedPreset
            ? tr("Задать вручную...", "Custom...")
            : tr("Задать вручную (сейчас: \(formatSeconds(silenceSeconds)))...", "Custom (\(formatSeconds(silenceSeconds)))...")

        speedNormalItem.state = (speechSpeed == .normal) ? .on : .off
        speedFastItem.state = (speechSpeed == .fast) ? .on : .off
        speedVeryFastItem.state = (speechSpeed == .veryFast) ? .on : .off

        if eventTap != nil {
            let modeShort = (timerMode == .fromLastKey)
                ? tr("от последнего", "from last")
                : tr("от первого", "from first")
            let stateText = isEnabled ? tr("Активна", "Active") : tr("На паузе", "Paused")
            statusInfoItem.title = "\(stateText) • \(formatSeconds(silenceSeconds)) (\(modeShort))"
        } else {
            statusInfoItem.title = tr("Нет прав на перехват клавиш (см. ниже)", "Missing keyboard permission (see below)")
        }
        updateMenuBarTitle()
    }

    private func formatSeconds(_ value: Double) -> String {
        let unit = tr("сек", "s")
        if value.truncatingRemainder(dividingBy: 1) == 0 {
            return "\(Int(value)) \(unit)"
        }
        return String(format: "%.1f \(unit)", value)
    }

    private func updateMenuBarTitle() {
        let layout = currentLayout()
        let prefix = isEnabled ? "" : "⏸ "
        let label = layout.badge.isEmpty ? "⌨" : layout.badge
        statusItem?.button?.title = "\(prefix)\(label)"
    }

    // MARK: - Keyboard Layout Detection (Universal)

    private func baseLanguageCode(_ code: String) -> String {
        let parts = code.split(whereSeparator: { $0 == "-" || $0 == "_" })
        return parts.first.map { String($0).lowercased() } ?? code.lowercased()
    }

    private func currentLayout() -> LayoutInfo {
        guard let source = TISCopyCurrentKeyboardInputSource()?.takeRetainedValue() else {
            return LayoutInfo(id: "unknown", languageCode: "", localizedName: "", badge: "??")
        }

        var sourceID = ""
        if let rawID = TISGetInputSourceProperty(source, kTISPropertyInputSourceID) {
            sourceID = Unmanaged<CFString>.fromOpaque(rawID).takeUnretainedValue() as String
        }

        var localizedName = ""
        if let rawName = TISGetInputSourceProperty(source, kTISPropertyLocalizedName) {
            localizedName = Unmanaged<CFString>.fromOpaque(rawName).takeUnretainedValue() as String
        }

        var languages: [String] = []
        if let rawLangs = TISGetInputSourceProperty(source, kTISPropertyInputSourceLanguages) {
            if let arr = Unmanaged<CFArray>.fromOpaque(rawLangs).takeUnretainedValue() as? [String] {
                languages = arr
            }
        }

        var langCode = languages.first ?? ""
        if langCode.isEmpty {
            let lowerID = sourceID.lowercased()
            if lowerID.contains("abc") || lowerID.contains(".us") || lowerID.contains("british") || lowerID.contains("english") {
                langCode = "en"
            }
        }

        let badge: String
        if !langCode.isEmpty {
            badge = baseLanguageCode(langCode).uppercased()
        } else {
            let trimmed = String(localizedName.prefix(2)).uppercased()
            badge = trimmed.isEmpty ? "??" : trimmed
        }

        return LayoutInfo(
            id: sourceID.isEmpty ? localizedName : sourceID,
            languageCode: langCode,
            localizedName: localizedName,
            badge: badge
        )
    }

    private func findVoice(for languageCode: String) -> AVSpeechSynthesisVoice? {
        guard !languageCode.isEmpty else { return nil }
        if let exact = AVSpeechSynthesisVoice(language: languageCode) {
            return exact
        }
        let base = baseLanguageCode(languageCode)
        if let byBase = AVSpeechSynthesisVoice(language: base) {
            return byBase
        }
        return AVSpeechSynthesisVoice.speechVoices().first {
            baseLanguageCode($0.language) == base
        }
    }

    private func languageDisplayName(for languageCode: String, in localeIdentifier: String, fallback: String) -> String {
        guard !languageCode.isEmpty else { return fallback }
        let locale = Locale(identifier: localeIdentifier)
        let base = baseLanguageCode(languageCode)
        if let name = locale.localizedString(forLanguageCode: base), !name.isEmpty {
            return name
        }
        return fallback
    }

    private func resolveAnnouncement(for layout: LayoutInfo) -> (text: String, voice: AVSpeechSynthesisVoice?) {
        let systemLang = Locale.preferredLanguages.first ?? "en-US"

        switch voiceLanguageMode {
        case .layoutLanguage:
            if !layout.languageCode.isEmpty, let voice = findVoice(for: layout.languageCode) {
                let text = languageDisplayName(
                    for: layout.languageCode,
                    in: layout.languageCode,
                    fallback: layout.localizedName
                )
                return (text, voice)
            }
            // Fallback if macOS does not have a voice installed for this layout's language
            let sysText = languageDisplayName(for: layout.languageCode, in: systemLang, fallback: layout.localizedName)
            let sysVoice = findVoice(for: systemLang) ?? findVoice(for: "en-US")
            return (sysText, sysVoice)

        case .systemLanguage:
            let text = languageDisplayName(for: layout.languageCode, in: systemLang, fallback: layout.localizedName)
            let voice = findVoice(for: systemLang) ?? findVoice(for: "en-US")
            return (text, voice)

        case .english:
            let text = languageDisplayName(for: layout.languageCode, in: "en", fallback: layout.localizedName)
            let voice = findVoice(for: "en-US") ?? findVoice(for: "en")
            return (text, voice)
        }
    }

    // MARK: - Event Tap & Layout Observer

    private func observeLayoutChanges() {
        lastKnownLayoutID = currentLayout().id
        DistributedNotificationCenter.default().addObserver(
            self,
            selector: #selector(handleInputSourceChanged),
            name: Notification.Name(kTISNotifySelectedKeyboardInputSourceChanged as String),
            object: nil
        )
    }

    @objc private func handleInputSourceChanged() {
        DispatchQueue.main.async { [weak self] in
            guard let self = self else { return }
            let layout = self.currentLayout()
            self.updateMenuBarTitle()
            guard self.isEnabled, self.announceOnLayoutSwitch else {
                self.lastKnownLayoutID = layout.id
                return
            }
            if layout.id != self.lastKnownLayoutID {
                self.lastKnownLayoutID = layout.id
                self.announceLayout(layout)
                let now = Date()
                self.lastKeyTime = now
                self.mutedUntil = now.addingTimeInterval(self.silenceSeconds)
            }
        }
    }

    private func startEventTap(promptForPermission: Bool) {
        if promptForPermission {
            let options = [kAXTrustedCheckOptionPrompt.takeUnretainedValue() as String: true] as CFDictionary
            _ = AXIsProcessTrustedWithOptions(options)
        }

        let mask = CGEventMask(1 << CGEventType.keyDown.rawValue)
        guard let tap = CGEvent.tapCreate(
            tap: .cgSessionEventTap,
            place: .headInsertEventTap,
            options: .listenOnly,
            eventsOfInterest: mask,
            callback: eventTapCallback,
            userInfo: Unmanaged.passUnretained(self).toOpaque()
        ) else {
            refreshMenuState()
            schedulePermissionRetry()
            return
        }

        permissionRetryTimer?.invalidate()
        permissionRetryTimer = nil

        eventTap = tap
        let source = CFMachPortCreateRunLoopSource(kCFAllocatorDefault, tap, 0)
        runLoopSource = source
        CFRunLoopAddSource(CFRunLoopGetMain(), source, .commonModes)
        CGEvent.tapEnable(tap: tap, enable: true)
        refreshMenuState()
    }

    private func schedulePermissionRetry() {
        guard permissionRetryTimer == nil else { return }
        permissionRetryTimer = Timer.scheduledTimer(withTimeInterval: 2.0, repeats: true) { [weak self] _ in
            self?.startEventTap(promptForPermission: false)
        }
    }

    func reenableTap() {
        if let tap = eventTap {
            CGEvent.tapEnable(tap: tap, enable: true)
        }
    }

    func handleKeyDown(isRepeat: Bool) {
        guard isEnabled else { return }
        let now = Date()

        switch timerMode {
        case .fromLastKey:
            let shouldSpeak: Bool
            if let last = lastKeyTime {
                shouldSpeak = now.timeIntervalSince(last) >= silenceSeconds
            } else {
                shouldSpeak = true
            }
            lastKeyTime = now
            if shouldSpeak && !isRepeat {
                announceCurrentLayout()
            }

        case .fromFirstKey:
            let shouldSpeak: Bool
            if let until = mutedUntil {
                shouldSpeak = now >= until
            } else {
                shouldSpeak = true
            }
            if shouldSpeak && !isRepeat {
                mutedUntil = now.addingTimeInterval(silenceSeconds)
                announceCurrentLayout()
            }
        }
    }

    // MARK: - Speech

    private func announceCurrentLayout() {
        let layout = currentLayout()
        lastKnownLayoutID = layout.id
        updateMenuBarTitle()
        announceLayout(layout)
    }

    private func announceLayout(_ layout: LayoutInfo) {
        let (text, voice) = resolveAnnouncement(for: layout)
        guard !text.isEmpty else { return }
        if synthesizer.isSpeaking {
            synthesizer.stopSpeaking(at: .immediate)
        }
        let utterance = AVSpeechUtterance(string: text)
        utterance.voice = voice
        utterance.rate = speechSpeed.rate
        synthesizer.speak(utterance)
    }

    // MARK: - Menu Actions

    @objc private func toggleEnabled() {
        isEnabled.toggle()
        if isEnabled {
            lastKeyTime = nil
            mutedUntil = nil
        }
        refreshMenuState()
    }

    @objc private func resetSilenceTimer() {
        lastKeyTime = nil
        mutedUntil = nil
    }

    @objc private func selectPresetTimer(_ sender: NSMenuItem) {
        if let seconds = sender.representedObject as? Double {
            silenceSeconds = seconds
            lastKeyTime = nil
            mutedUntil = nil
            saveSettings()
            refreshMenuState()
        }
    }

    @objc private func promptCustomTimer() {
        NSApp.activate(ignoringOtherApps: true)
        let alert = NSAlert()
        alert.messageText = tr("Таймер молчания (в секундах)", "Silence Timer (seconds)")
        alert.informativeText = tr("Введите количество секунд (например, 7 или 45):", "Enter number of seconds (e.g. 7 or 45):")
        alert.addButton(withTitle: tr("Сохранить", "Save"))
        alert.addButton(withTitle: tr("Отмена", "Cancel"))

        let input = NSTextField(frame: NSRect(x: 0, y: 0, width: 200, height: 24))
        input.stringValue = "\(Int(silenceSeconds))"
        alert.accessoryView = input

        if alert.runModal() == .alertFirstButtonReturn {
            let text = input.stringValue.replacingOccurrences(of: ",", with: ".").trimmingCharacters(in: .whitespaces)
            if let value = Double(text), value >= 1.0, value <= 86400.0 {
                silenceSeconds = value
                lastKeyTime = nil
                mutedUntil = nil
                saveSettings()
                refreshMenuState()
            }
        }
    }

    @objc private func selectModeLastKey() {
        timerMode = .fromLastKey
        lastKeyTime = nil
        mutedUntil = nil
        saveSettings()
        refreshMenuState()
    }

    @objc private func selectModeFirstKey() {
        timerMode = .fromFirstKey
        lastKeyTime = nil
        mutedUntil = nil
        saveSettings()
        refreshMenuState()
    }

    @objc private func selectVoiceModeLayout() {
        voiceLanguageMode = .layoutLanguage
        saveSettings()
        refreshMenuState()
    }

    @objc private func selectVoiceModeSystem() {
        voiceLanguageMode = .systemLanguage
        saveSettings()
        refreshMenuState()
    }

    @objc private func selectVoiceModeEnglish() {
        voiceLanguageMode = .english
        saveSettings()
        refreshMenuState()
    }

    @objc private func toggleAnnounceOnSwitch() {
        announceOnLayoutSwitch.toggle()
        saveSettings()
        refreshMenuState()
    }

    @objc private func selectSpeedNormal() {
        speechSpeed = .normal
        saveSettings()
        refreshMenuState()
    }

    @objc private func selectSpeedFast() {
        speechSpeed = .fast
        saveSettings()
        refreshMenuState()
    }

    @objc private func selectSpeedVeryFast() {
        speechSpeed = .veryFast
        saveSettings()
        refreshMenuState()
    }

    @objc private func testSpeech() {
        announceCurrentLayout()
    }

    @objc private func openPrivacySettings() {
        if let url = URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_Accessibility") {
            NSWorkspace.shared.open(url)
        }
    }

    @objc private func quitApp() {
        NSApp.terminate(nil)
    }
}

let app = NSApplication.shared
let delegate = AppDelegate()
app.delegate = delegate
app.setActivationPolicy(.accessory)
app.run()
