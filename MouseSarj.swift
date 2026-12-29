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
        didSet { UserDefaults.standard.set(changedOn, forKey: "changedOn") }
    }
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

    func refresh() {
        battery = readMouseBattery()
        receiverConnected = !((IOHIDManagerCopyDevices(hid) as? Set<IOHIDDevice>) ?? []).isEmpty
        // Re-publish so the day counter rolls over at midnight.
        objectWillChange.send()
    }

    var menuText: String {
        if let battery { return "%\(battery.percent)" }
        if let changedOn { return "\(daysSince(changedOn)) gün" }
        return "?"
    }
}

struct Panel: View {
    @ObservedObject var model: Model

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            if let battery = model.battery {
                Text(battery.name).font(.headline)
                Text("%\(battery.percent)").font(.system(size: 34, weight: .semibold)).monospacedDigit()
                ProgressView(value: Double(battery.percent), total: 100)
                    .tint(battery.percent <= 20 ? .red : .green)
                    .accessibilityLabel("Mouse şarjı")
            } else {
                Text(model.receiverConnected ? "Microsoft kablosuz mouse" : "Pil yüzdesi yok").font(.headline)
                Text(model.receiverConnected
                     ? "Bu mouse pil yüzdesi bildirmiyor."
                     : "Bağlı mouse pil yüzdesi bildirmiyor.")
                    .foregroundStyle(.secondary)
                Divider()
                if let changedOn = model.changedOn {
                    Text("Pil \(daysSince(changedOn)) gündür takılı").font(.title3.weight(.semibold))
                    DatePicker("Değişim tarihi", selection: Binding(get: { changedOn }, set: { model.changedOn = $0 }),
                               in: ...Date.now, displayedComponents: .date)
                }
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
    print("ok")
    exit(0)
}
