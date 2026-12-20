import Foundation
import CoreGraphics

struct PixelSize: Equatable, Hashable, Identifiable {
    let width: Int
    let height: Int
    var id: String { "\(width)×\(height)" }
    var size: CGSize { CGSize(width: CGFloat(width), height: CGFloat(height)) }

    init(_ width: Int, _ height: Int) {
        self.width = width
        self.height = height
    }

    init?(wire: [String: Any]) {
        guard let w = StreamWire.integer(wire["w"]), let h = StreamWire.integer(wire["h"]),
              (640...4096).contains(w), (480...4096).contains(h), w * h <= 4096 * 2304 else { return nil }
        self.init(w, h)
    }
}

enum StreamWire {
    static func number(_ value: Any?) -> Double? {
        let d = (value as? NSNumber)?.doubleValue ?? (value as? String).flatMap { Double($0) }
        guard let d, d.isFinite, abs(d) <= 1_000_000_000 else { return nil }
        return d
    }
    static func integer(_ value: Any?) -> Int? {
        guard let d = number(value) else { return nil }
        return Int(exactly: d)
    }
    static func flag(_ value: Any?) -> Bool {
        (value as? NSNumber)?.boolValue ?? false
    }
    static func name(_ value: Any?) -> String? {
        guard let name = value as? String, !name.isEmpty, name.utf8.count <= 256 else { return nil }
        return name
    }

    static func monitors(_ value: Any?) -> [MonitorOption] {
        guard let list = value as? [Any] else { return [] }
        var seen = Set<String>()
        return list.prefix(64).compactMap { item -> MonitorOption? in
            guard let dict = item as? [String: Any], let name = name(dict["name"]),
                  seen.insert(name.lowercased()).inserted else { return nil }
            let primary = flag(dict["primary"])
            let virtual = flag(dict["virtual"])
            var modes: [PixelSize] = []
            if virtual, !primary, let values = dict["modes"] as? [[String: Any]] {
                for v in values.prefix(96) {
                    if let size = PixelSize(wire: v), !modes.contains(size) { modes.append(size) }
                }
            }
            return MonitorOption(name: name,
                                 label: String(((dict["label"] as? String) ?? "").prefix(200)),
                                 width: max(0, min(32768, integer(dict["w"]) ?? 0)),
                                 height: max(0, min(32768, integer(dict["h"]) ?? 0)),
                                 isPrimary: primary, isVirtual: virtual,
                                 hz: max(0, min(1000, integer(dict["hz"]) ?? 0)), modes: modes)
        }
    }

    static func settings(_ value: [String: Any], base: CaptureSettings, monitors: [MonitorOption]) -> CaptureSettings {
        var next = base
        if let fps = integer(value["fps"]) { next.fps = min(120, max(5, fps)) }
        if let limit = integer(value["maxw"]) { next.maxw = min(4096, max(640, limit)) }
        if let quality = integer(value["quality"]) { next.quality = CaptureSettings.clampQuality(quality) }
        if let display = name(value["display"]) { next.display = display }
        if let raw = value["mode"] as? String, let mode = CaptureMode(rawValue: raw) { next.mode = mode }
        if let picked = monitors.first(where: { $0.name == next.display }) {
            next.mode = picked.isPrimary ? .mirror : .extend
        }
        return next
    }
}

/// All picker actions update a single draft. Programmatic updates never feed
/// back into the mode picker, or overwrite an unsent slider change.
struct DisplayDraft: Equatable {
    static let presetQuality = 60
    var settings: CaptureSettings
    var virtualSize: PixelSize?
    private(set) var unavailable = false
    private var previousExtension: String?
    private var edited = Set<String>()
    var dirty: Bool { !edited.isEmpty }

    init(_ current: CaptureSettings, monitors: [MonitorOption]) {
        settings = current
        if current.mode == .extend { previousExtension = current.display }
        synchronize(current, monitors: monitors)
    }

    func selected(in list: [MonitorOption]) -> MonitorOption? {
        list.first { $0.name == settings.display && $0.isPrimary == (settings.mode == .mirror) }
    }

    // Use the same proportional scaling and midpoint rounding as CaptureEngine.
    // A larger cap cannot manufacture pixels on a smaller source display.
    func projectedSize(in list: [MonitorOption]) -> PixelSize? {
        guard !unavailable, let screen = selected(in: list) else { return nil }
        let source = virtualSize ?? PixelSize(screen.width, screen.height)
        guard source.width > 0, source.height > 0 else { return nil }
        let width = min(source.width, settings.maxw)
        let height = (Double(width) * Double(source.height) / Double(source.width)).rounded(.toNearestOrEven)
        return PixelSize(width, max(1, Int(height)))
    }

    mutating func changeMode(_ mode: CaptureMode, monitors: [MonitorOption]) {
        edited.insert("display")
        settings.mode = mode
        let best: MonitorOption?
        if mode == .mirror {
            best = monitors.first(where: { $0.isPrimary })
        } else {
            let other = monitors.filter { !$0.isPrimary }
            best = other.first(where: { $0.name == previousExtension })
                ?? other.first(where: { $0.isVirtual && !$0.modes.isEmpty })
                ?? other.first(where: { $0.isVirtual }) ?? other.first
        }
        if let best { choose(best) }
        else { settings.display = ""; unavailable = true; virtualSize = nil }
    }

    mutating func choose(_ monitor: MonitorOption) {
        edited.insert("display")
        if settings.display != monitor.name { virtualSize = nil }
        settings.mode = monitor.isPrimary ? .mirror : .extend
        settings.display = monitor.name
        unavailable = false
        if !monitor.isPrimary { previousExtension = monitor.name }
    }

    mutating func chooseModeSize(_ size: PixelSize, monitors: [MonitorOption]) {
        guard let monitor = selected(in: monitors), !monitor.isPrimary, monitor.isVirtual,
              monitor.modes.contains(size) else { return }
        edited.formUnion(["display", "maxw"])
        virtualSize = size
        settings.maxw = CaptureSettings.maxwOptions.contains(size.width) ? size.width : 4096
    }

    mutating func changeLimit(_ limit: Int) {
        virtualSize = nil
        settings.maxw = CaptureSettings.nearestMaxw(limit)
        edited.insert("maxw")
    }
    func presetSize(in monitors: [MonitorOption]) -> PixelSize? {
        let native = PixelSize(2560,1600)
        guard let display = selected(in: monitors), display.isVirtual, !display.isPrimary,
              display.modes.contains(native) else { return nil }
        return native
    }

    mutating func lowLatencyPreset(monitors: [MonitorOption]) {
        changeFps(60)
        changeQuality(Self.presetQuality)
        if let target = presetSize(in: monitors) { chooseModeSize(target, monitors: monitors) }
        else { changeLimit(2560) }
    }

    mutating func changeFps(_ fps: Int) {
        settings.fps = CaptureSettings.nearestFps(fps)
        edited.insert("fps")
    }
    mutating func changeQuality(_ quality: Int) {
        settings.quality = CaptureSettings.clampQuality(quality)
        edited.insert("quality")
    }

    mutating func synchronize(_ value: CaptureSettings, monitors: [MonitorOption]) {
        if !edited.contains("fps") { settings.fps = value.fps }
        if !edited.contains("maxw") { settings.maxw = value.maxw }
        if !edited.contains("quality") { settings.quality = value.quality }
        if !edited.contains("display") {
            settings.mode = value.mode
            settings.display = value.display
            if let target = monitors.first(where: { $0.name == value.display }) {
                settings.mode = target.isPrimary ? .mirror : .extend
                if !target.isPrimary { previousExtension = target.name }
            } else if settings.display.isEmpty && settings.mode == .mirror {
                settings.display = monitors.first(where: { $0.isPrimary })?.name ?? ""
            }
        }
        if settings.display.isEmpty, edited.contains("display"), settings.mode == .extend,
           let next = monitors.first(where: { !$0.isPrimary && $0.isVirtual }) ?? monitors.first(where: { !$0.isPrimary }) {
            choose(next)
        }
        unavailable = selected(in: monitors) == nil
        if let virtualSize, selected(in: monitors)?.modes.contains(virtualSize) != true {
            self.virtualSize = nil
            unavailable = true
        }
    }

    func request(monitors: [MonitorOption], rid: Int) -> [String: Any]? {
        guard !unavailable, let target = selected(in: monitors) else { return nil }
        var body: [String: Any] = [
            "t": "settings", "rid": rid, "fps": settings.fps, "maxw": settings.maxw,
            "quality": settings.quality, "mode": settings.mode.rawValue, "display": target.name
        ]
        if let size = virtualSize {
            guard !target.isPrimary, target.isVirtual, target.modes.contains(size) else { return nil }
            if size.width != target.width || size.height != target.height {
                body["virtualMode"] = ["w": size.width, "h": size.height, "fromW": target.width, "fromH": target.height]
            }
        }
        return body
    }
}
