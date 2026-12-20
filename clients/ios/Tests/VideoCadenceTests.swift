import XCTest
import Foundation
@testable import PadScreen

final class VideoCadenceTests: XCTestCase {
    func testDirectDeliveryNeverWaitsForATickOrBuildsABacklog() {
        var queue = VideoFrameGate<Int>()
        queue.mode = nil
        XCTAssertFalse(queue.offer(1))
        XCTAssertFalse(queue.beginRefresh(on: .ready))
        queue.mode = .direct
        XCTAssertTrue(queue.beginRefresh(on: .ready))
        XCTAssertFalse(queue.beginRefresh())
        XCTAssertTrue(queue.offer(2))
        XCTAssertEqual(queue.takeLatest(), 2)
        XCTAssertFalse(queue.offer(3))
        XCTAssertFalse(queue.beginRefresh(on: .ready))
        XCTAssertTrue(queue.offer(4))
        queue.finish()
        // No simulated display callback between frame 2 and frame 4.
        XCTAssertTrue(queue.beginRefresh(on: .ready))
        XCTAssertEqual(queue.takeLatest(), 4)
        queue.finish()
        XCTAssertFalse(queue.beginRefresh(on: .ready))
        XCTAssertFalse(queue.beginRefresh())
        _ = queue.offer(5)
        XCTAssertTrue(queue.beginRefresh(on: .ready))
        queue.mode = nil
        XCTAssertNil(queue.takeLatest())
        queue.finish()
        queue.mode = .standard
        XCTAssertFalse(queue.beginRefresh(on: .ready))
        XCTAssertTrue(queue.beginRefresh())
        XCTAssertEqual(queue.takeLatest(), 5)
        queue.finish()
        queue.mode = .direct
        queue.stop()
        XCTAssertFalse(queue.offer(6))
        XCTAssertFalse(queue.beginRefresh(on: .ready))
    }

    func testIrregularDeliveryUsesAllAvailableFramesWithoutClockQuantization() {
        for fps in [60, 120] {
            var queue = VideoFrameGate<Int>()
            queue.mode = .direct
            var shown = [Int]()
            for n in 1...(fps * 10) {
                // Distinct pictures can straddle a tick in either direction.
                if n % 2 == 0 { XCTAssertFalse(queue.beginRefresh()) }
                XCTAssertFalse(queue.offer(n))
                XCTAssertFalse(queue.beginRefresh())
                XCTAssertTrue(queue.beginRefresh(on: .ready))
                if let latest = queue.takeLatest() { shown.append(latest) }
                queue.finish()
            }
            XCTAssertEqual(shown, Array(1...(fps * 10)))
        }
    }

    func testTimingOnlyPairsTheSameVisiblePicture() throws {
        var counters = RenderCounters()
        var meter = RenderMeter()
        XCTAssertNil(meter.sample(counters, at: 10))
        counters.visible(decoded: 10, committed: 10.002, displayed: 10.012)
        counters.visible(decoded: 10.020, committed: 10.022, displayed: 10.040)
        counters.visible(decoded: 10.021, committed: 10.019, displayed: 10.041)
        counters.visible(decoded: 10.050, committed: 10.051, displayed: 0)
        let sample = try XCTUnwrap(meter.sample(counters, at: 11))
        XCTAssertEqual(sample.decodeCommit, 2, accuracy: 0.001)
        XCTAssertEqual(sample.commitDisplay, 14, accuracy: 0.001)
        XCTAssertEqual(sample.displayOver25, 1)
        let idle = try XCTUnwrap(meter.sample(counters, at: 12))
        XCTAssertEqual(idle.decodeCommit, -1)
        XCTAssertEqual(idle.commitDisplay, -1)
        XCTAssertEqual(idle.displayOver25, 0)
    }

    func testRateLimitAndHighRefreshOptions() {
        XCTAssertEqual(VideoRefreshPolicy.limit(target: 120, source: 60, screen: 120), 60)
        XCTAssertEqual(VideoRefreshPolicy.limit(target: 120, source: 120, screen: 60), 60)
        XCTAssertEqual(VideoRefreshPolicy.limit(target: 120, source: 120, screen: 120), 120)
        XCTAssertEqual(VideoRefreshPolicy.limit(target: 120, source: 59, screen: 120), 60)
        XCTAssertEqual(VideoRefreshPolicy.limit(target: 90, source: 0, screen: 120), 90)
        XCTAssertEqual(VideoRefreshPolicy.limit(target: 30, source: 60, screen: 60), 30)
    }

    func testOnlyNewestPictureSurvivesDrawableWait() {
        var frames = VideoFrameGate<Int>()
        XCTAssertFalse(frames.beginRefresh())
        XCTAssertFalse(frames.offer(10))
        XCTAssertTrue(frames.beginRefresh())
        XCTAssertTrue(frames.offer(11))
        XCTAssertTrue(frames.offer(12))
        XCTAssertFalse(frames.beginRefresh())
        XCTAssertEqual(frames.takeLatest(), 12)
        XCTAssertFalse(frames.offer(13))
        XCTAssertFalse(frames.beginRefresh())
        frames.finish()
        XCTAssertTrue(frames.beginRefresh())
        frames.stop()
        XCTAssertNil(frames.takeLatest())
        frames.finish()
        XCTAssertFalse(frames.offer(14))
        XCTAssertFalse(frames.beginRefresh())
    }

    func testNativeAndFasterSourcesDoNotQueueOrHalve() {
        for rate in [60, 90, 120] {
            var queue = VideoFrameGate<Int>()
            var offered = 0, skipped = 0, presented = 0
            for tick in 1...600 {
                while offered < tick * rate / 60 {
                    offered += 1
                    if queue.offer(offered) { skipped += 1 }
                }
                XCTAssertTrue(queue.beginRefresh())
                XCTAssertEqual(queue.takeLatest(), offered)
                queue.finish()
                XCTAssertFalse(queue.beginRefresh())
                presented += 1
            }
            XCTAssertEqual(presented, 600)
            XCTAssertEqual(skipped, 10 * (rate - 60))
        }
    }

    func testScreenRateAndRecoveryAreBounded() {
        XCTAssertEqual(VideoRefreshPolicy.rate(target: 120, screen: 60), 60)
        XCTAssertEqual(VideoRefreshPolicy.rate(target: 60, screen: 120), 60)
        XCTAssertEqual(VideoRefreshPolicy.rate(target: 120, screen: 120), 120)
        XCTAssertEqual(VideoRefreshPolicy.rate(target: 30, screen: 60), 60)
        var policy = VideoRefreshPolicy()
        for i in 0..<240 {
            if i % 2 == 0 { policy.tick() }
            XCTAssertFalse(policy.received(at: Double(i) / 30, target: 60)) // 30 FPS source
        }
        policy = VideoRefreshPolicy()
        for i in 0..<180 {
            policy.tick()
            policy.didPresent()
            XCTAssertFalse(policy.received(at: Double(i) / 60, target: 60))
        }
        var changed = false
        for i in 180..<400 {
            if i % 2 == 0 { policy.tick(); policy.didPresent() }
            if policy.received(at: Double(i) / 60, target: 60) { changed = true; break }
        }
        XCTAssertTrue(changed)
        var stalled = VideoRefreshPolicy()
        XCTAssertFalse(stalled.received(at: 0, target: 60))
        XCTAssertTrue(stalled.received(at: 1.2, target: 60))
    }

    func testHalfTheFramesVisibleDespiteNormalClock() {
        var policy = VideoRefreshPolicy()
        var switchedAt: Int?
        for frame in 0...150 {
            policy.tick()
            if frame.isMultiple(of: 2) { policy.didPresent() }
            if policy.received(at: Double(frame) / 60, target: 60) {
                switchedAt = frame
                break
            }
        }
        XCTAssertEqual(switchedAt, 120)
    }

    func testDirectUsesVisibleFramesEvenWhenTheObserverIsThrottled() {
        var policy = VideoRefreshPolicy()
        for frame in 0...240 {
            // Direct rendering is independent of CADisplayLink callbacks.
            if frame > 120 && frame.isMultiple(of: 2) { policy.tick() }
            policy.didPresent()
            XCTAssertFalse(policy.received(at: Double(frame) / 60, target: 60, direct: true))
        }
        // An idle or 30 FPS source alone must not trigger recovery.
        for frame in 1...120 {
            policy.didPresent()
            XCTAssertFalse(policy.received(at: 4 + Double(frame) / 30, target: 60, direct: true))
        }
        var recovered = false
        for frame in 1...130 {
            policy.tick()
            if frame.isMultiple(of: 2) { policy.didPresent() }
            if policy.received(at: 8 + Double(frame) / 60, target: 60, direct: true) {
                recovered = true
                break
            }
        }
        XCTAssertTrue(recovered)
    }

    func testRenderReportIsAnIntervalNotACumulativeCount() {
        var stats = RenderCounters()
        var meter = RenderMeter()
        XCTAssertNil(meter.sample(stats, at: 10))
        stats.ticks = 120
        stats.skipped = 12
        stats.submitted = 108
        stats.waitMs = 864
        let report = meter.sample(stats, at: 12)
        XCTAssertEqual(report?.linkFPS, 60)
        XCTAssertEqual(report?.skipped, 12)
        XCTAssertEqual(report?.waitMs, 8)
        let idle = meter.sample(stats, at: 13)
        XCTAssertEqual(idle?.skipped, 0)
        XCTAssertEqual(idle?.waitMs, -1)
        XCTAssertNil(meter.sample(RenderCounters(), at: 14))
    }

    func testDroppedDrawablesAndMissingTimingSlots() {
        XCTAssertNil(VideoPresentation.time(0, decoded: 5))
        XCTAssertNil(VideoPresentation.time(.nan, decoded: 5))
        XCTAssertNil(VideoPresentation.time(4.8, decoded: 5))
        XCTAssertEqual(VideoPresentation.time(5.02, decoded: 5), 5.02)
        var timing = VideoPresentation()
        XCTAssertEqual((1...18).filter { timing.shouldReport(UInt64($0)) }, [6,12,18])
        timing = VideoPresentation()
        XCTAssertEqual(stride(from: 1, through: 19, by: 2).filter { timing.shouldReport(UInt64($0)) }, [7,13,19])
        XCTAssertFalse(timing.shouldReport(0))
    }
}
