import IOKit.hid
import SwiftUI

/// Decodes the receiver's 2-bit status reports; every other report (media keys etc.) is ignored.
func statusSignal(id: UInt32, bytes: [UInt8]) -> String? {
    guard bytes.count >= 2 else { return nil }
    switch id {
    case 0x14: return "Mouse kodu: \(bytes[1] & 3)"
    case 0x04: return "Klavye kodu: \(bytes[1] & 3)"
    default: return nil
    }
}

func daysSince(_ date: Date, now: Date = .now) -> Int {
    let cal = Calendar.current
    return max(0, cal.dateComponents([.day], from: cal.startOfDay(for: date), to: cal.startOfDay(for: now)).day ?? 0)
}

/// Battery wear, counted in days of typical use.
/// The 180-day life is Microsoft's rating for its Mobile Mouse 1850. The idle/active rates are assumptions:
/// they add up to one day of wear for 4 active and 20 idle hours.
enum Wear {
    static let lifeDays = 180.0, idle = 1.0 / 3, active = 13.0 / 3

    /// `before` and `now` are packet counts; nil means the count could not be read.
    /// `sameRun` is false for the first reading after the app starts.
    static func days(seconds: Double, before: Int?, now: Int?, sameRun: Bool) -> Double {
        var rate = 1.0 // Unknown: the app was closed, or the counter restarted or cannot be read.
        if sameRun, seconds > 300 {
            rate = idle // The app runs every minute, so the computer was asleep.
        } else if let before, let now {
            if now == before { rate = idle } else if now > before, seconds <= 300 { rate = active }
        }
        return max(0, seconds) / 86400 * rate
    }

    /// Never 0: a mouse that still works is not empty.
    static func percent(used: Double) -> Int { Int(min(100, max(1, (100 * (1 - used / lifeDays)).rounded()))) }
}

/// Packets received from mice since they were plugged in, read without opening them (no permission needed).
/// "DebugState" is undocumented, so callers must cope with nil.
func mousePackets() -> Int? {
    var iterator: io_iterator_t = 0
    let match = ["IOProviderClass": "IOHIDDevice",
                 "IOPropertyMatch": ["PrimaryUsagePage": kHIDPage_GenericDesktop, "PrimaryUsage": kHIDUsage_GD_Mouse]] as CFDictionary
    guard IOServiceGetMatchingServices(kIOMainPortDefault, match, &iterator) == KERN_SUCCESS else { return nil }
    defer { IOObjectRelease(iterator) }
    var total: Int?
    while case let service = IOIteratorNext(iterator), service != 0 {
        defer { IOObjectRelease(service) }
        func prop(_ key: String) -> Any? { IORegistryEntryCreateCFProperty(service, key as CFString, nil, 0)?.takeRetainedValue() }
        if (prop("Product") as? String)?.localizedCaseInsensitiveContains("trackpad") == true || prop("Built-In") as? Bool == true { continue }
        if let count = (prop("DebugState") as? [String: Any])?["InputReportCount"] as? Int { total = (total ?? 0) + count }
    }
    return total
}

/// First mouse that publishes a real battery percentage to macOS.
func readMouseBattery() -> (name: String, percent: Int)? {
    var iterator: io_iterator_t = 0
    let match = ["IOPropertyExistsMatch": "BatteryPercent"] as CFDictionary
    guard IOServiceGetMatchingServices(kIOMainPortDefault, match, &iterator) == KERN_SUCCESS else { return nil }
    defer { IOObjectRelease(iterator) }
    while case let service = IOIteratorNext(iterator), service != 0 {
        defer { IOObjectRelease(service) }
        func prop(_ key: String) -> Any? {
            IORegistryEntrySearchCFProperty(service, kIOServicePlane, key as CFString, nil,
                                            IOOptionBits(kIORegistryIterateRecursively | kIORegistryIterateParents))
        }
        let name = prop("Product") as? String ?? "Mouse"
        // Trackpads also identify as HID mice.
        if prop("PrimaryUsagePage") as? Int == kHIDPage_GenericDesktop,
           prop("PrimaryUsage") as? Int == kHIDUsage_GD_Mouse,
           !name.localizedCaseInsensitiveContains("trackpad"),
           let percent = prop("BatteryPercent") as? Int, (0...100).contains(percent) {
            return (name, percent)
        }
    }
    return nil
}

final class Model: ObservableObject {
    @Published var battery: (name: String, percent: Int)?
    @Published var receiverConnected = false
    @Published var signal: String?
    @Published var openError: IOReturn?
    @Published var changedOn = UserDefaults.standard.object(forKey: "changedOn") as? Date {
        didSet {
            UserDefaults.standard.set(changedOn, forKey: "changedOn")
            restartWear()
        }
    }
    @Published private var used = UserDefaults.standard.double(forKey: "usedDays")
    private var tick = UserDefaults.standard.object(forKey: "tick") as? Date
    private var packets = UserDefaults.standard.object(forKey: "packets") as? Int
    private var savedThisRun = false
    private let hid = IOHIDManagerCreate(kCFAllocatorDefault, 0)

    init() {
        // Only the consumer interface: the mouse/keyboard ones need Input Monitoring permission.
        IOHIDManagerSetDeviceMatching(hid, ["VendorID": 0x45e, "ProductID": 0x7b2, "PrimaryUsagePage": 12] as CFDictionary)
        IOHIDManagerRegisterInputReportCallback(hid, { context, _, _, _, id, report, length in
            let bytes = Array(UnsafeBufferPointer(start: report, count: length))
            guard let context, let text = statusSignal(id: id, bytes: bytes) else { return }
            let time = Date.now.formatted(date: .omitted, time: .shortened)
            Unmanaged<Model>.fromOpaque(context).takeUnretainedValue().signal = "\(text) (\(time))"
        }, Unmanaged.passUnretained(self).toOpaque())
        IOHIDManagerScheduleWithRunLoop(hid, CFRunLoopGetMain(), CFRunLoopMode.commonModes.rawValue)
        let result = IOHIDManagerOpen(hid, 0)
        if result != kIOReturnSuccess { openError = result }
        refresh()
        Timer.scheduledTimer(withTimeInterval: 60, repeats: true) { [weak self] _ in self?.refresh() }
    }

    /// Nothing was measured before now, so assume typical use since the battery went in.
    private func restartWear() {
        used = changedOn.map { Double(daysSince($0)) } ?? 0
        saveWear(at: .now, packets: mousePackets())
    }

    private func saveWear(at time: Date, packets count: Int?) {
        tick = time
        packets = count
        savedThisRun = true
        UserDefaults.standard.set(used, forKey: "usedDays")
        UserDefaults.standard.set(time, forKey: "tick")
        UserDefaults.standard.set(count, forKey: "packets")
    }

    var estimate: Int? { changedOn == nil ? nil : Wear.percent(used: used) }

    func refresh() {
        battery = readMouseBattery()
        if battery == nil, changedOn != nil {
            if let tick {
                let now = Date.now, count = mousePackets()
                used += Wear.days(seconds: now.timeIntervalSince(tick), before: packets, now: count, sameRun: savedThisRun)
                saveWear(at: now, packets: count)
            } else {
                restartWear()
            }
        }
        receiverConnected = !((IOHIDManagerCopyDevices(hid) as? Set<IOHIDDevice>) ?? []).isEmpty
        // Re-publish so the day counter rolls over at midnight.
        objectWillChange.send()
    }

    var menuText: String {
        if let battery { return "%\(battery.percent)" }
        if let estimate { return "~%\(estimate)" }
        return "?"
    }
}

struct Level: View {
    let text: String
    let percent: Int

    var body: some View {
        Text(text).font(.system(size: 34, weight: .semibold)).monospacedDigit()
        ProgressView(value: Double(percent), total: 100)
            .tint(percent <= 20 ? .red : .green)
            .accessibilityLabel("Mouse pili")
    }
}

struct Panel: View {
    @ObservedObject var model: Model

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            if let battery = model.battery {
                Text(battery.name).font(.headline)
                Level(text: "%\(battery.percent)", percent: battery.percent)
            } else {
                Text(model.receiverConnected ? "Microsoft kablosuz mouse" : "Mouse").font(.headline)
                if let estimate = model.estimate, let changedOn = model.changedOn {
                    Level(text: "~%\(estimate)", percent: estimate)
                    Text("Tahmini. Pil \(daysSince(changedOn) == 0 ? "bugün takıldı" : "\(daysSince(changedOn)) gündür takılı").").foregroundStyle(.secondary)
                } else {
                    Text("Pili ne zaman taktın?").font(.title3.weight(.semibold))
                    Text("Mouse yüzde bildirmiyor. Tahmin için tarih gerekli.").foregroundStyle(.secondary)
                }
                Divider()
                DatePicker("Değişim tarihi", selection: Binding(get: { model.changedOn ?? .now }, set: { model.changedOn = $0 }),
                           in: ...Date.now, displayedComponents: .date)
                Button("Pili bugün değiştirdim") { model.changedOn = .now }
            }
            if let signal = model.signal {
                Text("\(signal)\nAlıcıdan geldi, anlamı doğrulanmadı.").font(.caption).foregroundStyle(.secondary)
            }
            if let error = model.openError {
                Text("Alıcı dinlenemiyor (0x\(String(UInt32(bitPattern: error), radix: 16)))")
                    .font(.caption).foregroundStyle(.red)
            }
            Divider()
            Button("Çık") { NSApp.terminate(nil) }
        }
        .fixedSize(horizontal: false, vertical: true)
        .padding(16)
        .frame(width: 270, alignment: .leading)
        .onAppear { model.refresh() }
    }
}

@main
struct MouseSarjApp: App {
    @StateObject private var model = Model()

    init() {
        if CommandLine.arguments.contains("--selftest") { selfTest() }
    }

    var body: some Scene {
        MenuBarExtra {
            Panel(model: model)
        } label: {
            Image(systemName: "computermouse")
            Text(model.menuText)
        }
        .menuBarExtraStyle(.window)
    }
}

func selfTest() -> Never {
    precondition(statusSignal(id: 0x14, bytes: [0x14, 0xFE]) == "Mouse kodu: 2")
    precondition(statusSignal(id: 0x04, bytes: [0x04, 0x03]) == "Klavye kodu: 3")
    precondition(statusSignal(id: 0x07, bytes: [0x07, 0x01]) == nil)
    precondition(statusSignal(id: 0x14, bytes: [0x14]) == nil)
    let noon = Calendar.current.date(from: DateComponents(year: 2026, month: 12, day: 29, hour: 12))!
    precondition(daysSince(noon, now: noon) == 0)
    precondition(daysSince(noon.addingTimeInterval(-13 * 3600), now: noon) == 1)
    precondition(daysSince(noon.addingTimeInterval(86400), now: noon) == 0)
    precondition([0, 90, 162, 180, 400].map { Wear.percent(used: $0) } == [100, 50, 10, 1, 1])
    let day = 86400.0
    precondition(abs(1440 * Wear.days(seconds: 60, before: 5, now: 5, sameRun: true) - 1.0 / 3) < 1e-9, "idle")
    precondition(abs(240 * Wear.days(seconds: 60, before: 5, now: 9, sameRun: true) + 1200 * Wear.days(seconds: 60, before: 9, now: 9, sameRun: true) - 1) < 1e-9, "typical day")
    precondition(Wear.days(seconds: day, before: 5, now: 9, sameRun: false) == 1, "app was closed")
    precondition(Wear.days(seconds: day, before: 5, now: 5, sameRun: false) == 1.0 / 3, "app was closed, mouse unused")
    precondition(Wear.days(seconds: day, before: 5, now: 9, sameRun: true) == 1.0 / 3, "asleep, mouse woke it")
    precondition(Wear.days(seconds: day, before: 9, now: 5, sameRun: true) == 1.0 / 3, "asleep, counter restarted")
    precondition(Wear.days(seconds: 60, before: 9, now: 5, sameRun: true) == 60 / day, "restarted counter")
    precondition(Wear.days(seconds: 60, before: nil, now: 5, sameRun: true) == 60 / day, "unreadable counter")
    precondition(Wear.days(seconds: -60, before: 5, now: 9, sameRun: true) == 0, "clock set back")
    print("ok, mouse packets:", mousePackets().map(String.init) ?? "unreadable")
    exit(0)
}
