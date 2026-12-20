import XCTest
import Foundation
@testable import PadScreen

final class VideoCadenceTests: XCTestCase {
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
