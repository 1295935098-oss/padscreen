package com.padscreen.android

import android.annotation.SuppressLint
import android.content.Context
import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.graphics.PointF
import android.graphics.RectF
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import android.util.AttributeSet
import android.util.SparseArray
import android.view.HapticFeedbackConstants
import android.view.MotionEvent
import android.view.View
import android.view.ViewConfiguration
import kotlin.math.hypot
import kotlin.math.max
import kotlin.math.min
import kotlin.math.roundToInt

/**
 * 投屏画面 View：
 * - 用 [Canvas.drawBitmap] 按 aspect-fit 绘制 JPEG 帧，剩余区域 letterbox 为黑色；
 * - 同时处理触摸，把位置换算成 `0..1` 归一化坐标或触控板相对位移；
 * - 直接触控：按下先 `move` 再 `down`，拖动发 `move`，抬手发 `up`，长按 0.65s 发右键；
 * - 触控板：单指滑动发 `rmove`，轻点发左键，双指上下滑发 `scroll`，双指轻点发右键；
 * - letterbox 黑边不接受坐标，但仍会通过 [onInteraction] 唤出工具栏。
 *
 * 所有触摸逻辑都在 UI 线程，发送通过 [InputSink] 交给 OkHttp（非阻塞）。
 */
class StreamView @JvmOverloads constructor(
    context: Context,
    attrs: AttributeSet? = null,
    defStyleAttr: Int = 0
) : View(context, attrs, defStyleAttr) {

    /** 输入事件出口，由 [StreamActivity] 绑定到 [StreamClient]。 */
    interface InputSink {
        fun move(x: Double, y: Double)
        fun down(x: Double, y: Double)
        fun up(x: Double, y: Double)
        fun click(x: Double, y: Double, button: String)
        fun clickCurrent(button: String)
        fun remoteMove(dx: Double, dy: Double)
        fun scroll(dy: Double)
    }

    var inputSink: InputSink? = null

    /** 用户手指按下时回调，用于唤出/重置工具栏自动隐藏计时。 */
    var onInteraction: (() -> Unit)? = null

    var touchMode: TouchMode = TouchMode.DIRECT
        set(value) {
            if (field == value) return
            field = value
            resetGesture()
            invalidate()
        }

    private val handler = Handler(Looper.getMainLooper())
    private val paint = Paint(Paint.FILTER_BITMAP_FLAG or Paint.DITHER_FLAG)
    private val drawRect = RectF()
    private val reusablePoint = PointF()

    private var frame: Bitmap? = null
    private var fallbackWidth = 0
    private var fallbackHeight = 0

    private val density = resources.displayMetrics.density
    private val touchSlop = ViewConfiguration.get(context).scaledTouchSlop.toFloat()
    private val longPressSlop = touchSlop * 2.0f
    private val tapSlop = touchSlop * 1.5f
    private val twoFingerTapSlop = touchSlop * 2.5f

    // 触摸手势状态
    private val activePointers = SparseArray<PointF>()
    private var primaryPointerId = -1
    private var ignoreGesture = false
    private var ignoringLetterbox = false

    private var downAt = 0L
    private var downX = 0f
    private var downY = 0f
    private var movedDistance = 0f

    private var leftDown = false
    private var longPressFired = false

    private var twoFinger = false
    private var twoFingerStartedAt = 0L
    private var twoFingerMoved = 0f
    private var suppressSingleMove = false
    private var scrollAccumulator = 0f
    private var lastCentroid = PointF()

    private var lastMoveSentAt = 0L
    private var lastRemoteMoveSentAt = 0L

    init {
        setBackgroundColor(Color.BLACK)
        isClickable = true
        isFocusable = true
    }

    // ---------------------------------------------------------------- 画面

    fun setFrame(bitmap: Bitmap) {
        val previous = frame
        frame = bitmap
        if (previous != null && previous !== bitmap) {
            previous.recycle()
        }
        invalidate()
    }

    /** hello 的 w/h：在首帧到达前也能按正确比例计算触摸区域。 */
    fun setVideoSize(width: Int, height: Int) {
        if (fallbackWidth == width && fallbackHeight == height) return
        fallbackWidth = width
        fallbackHeight = height
        invalidate()
    }

    fun releaseFrame() {
        val previous = frame
        frame = null
        if (previous != null && !previous.isRecycled) previous.recycle()
        invalidate()
    }

    private fun sourceWidth(): Int = frame?.width ?: fallbackWidth
    private fun sourceHeight(): Int = frame?.height ?: fallbackHeight

    private fun computeVideoRect(out: RectF) {
        val imageWidth = sourceWidth()
        val imageHeight = sourceHeight()
        if (imageWidth <= 0 || imageHeight <= 0 || width <= 0 || height <= 0) {
            out.set(0f, 0f, width.toFloat(), height.toFloat())
            return
        }
        val scale = min(width.toFloat() / imageWidth, height.toFloat() / imageHeight)
        val drawWidth = imageWidth * scale
        val drawHeight = imageHeight * scale
        val left = (width - drawWidth) / 2f
        val top = (height - drawHeight) / 2f
        out.set(left, top, left + drawWidth, top + drawHeight)
    }

    fun videoRect(): RectF {
        val rect = RectF()
        computeVideoRect(rect)
        return rect
    }

    override fun onSizeChanged(w: Int, h: Int, oldw: Int, oldh: Int) {
        super.onSizeChanged(w, h, oldw, oldh)
        invalidate()
    }

    override fun onDraw(canvas: Canvas) {
        super.onDraw(canvas)
        canvas.drawColor(Color.BLACK)
        val bitmap = frame ?: return
        if (bitmap.isRecycled) return
        computeVideoRect(drawRect)
        if (drawRect.width() <= 0f || drawRect.height() <= 0f) return
        canvas.drawBitmap(bitmap, null, drawRect, paint)
    }

    override fun onDetachedFromWindow() {
        super.onDetachedFromWindow()
        resetGesture()
        releaseFrame()
    }

    // ---------------------------------------------------------------- 触摸

    @SuppressLint("ClickableViewAccessibility")
    override fun onTouchEvent(event: MotionEvent): Boolean {
        if (event.actionMasked == MotionEvent.ACTION_DOWN) {
            onInteraction?.invoke()
            handler.removeCallbacks(longPressRunnable)
        }
        if (inputSink == null) return true
        when (event.actionMasked) {
            MotionEvent.ACTION_DOWN -> handleDown(event)
            MotionEvent.ACTION_POINTER_DOWN -> handlePointerDown(event)
            MotionEvent.ACTION_MOVE -> handleMove(event)
            MotionEvent.ACTION_POINTER_UP -> handlePointerUp(event)
            MotionEvent.ACTION_UP -> handleUp(event)
            MotionEvent.ACTION_CANCEL -> cancelGesture()
        }
        return true
    }

    private fun handleDown(event: MotionEvent) {
        resetGestureState()
        ignoreGesture = false
        ignoringLetterbox = false

        val rect = videoRect()
        val x = event.x
        val y = event.y
        if (rect.width() <= 0f || rect.height() <= 0f || !rect.contains(x, y)) {
            // 黑边：不发送坐标，只把它当作唤出工具栏的点击。
            ignoringLetterbox = true
            return
        }

        activePointers.put(event.getPointerId(0), PointF(x, y))
        primaryPointerId = event.getPointerId(0)
        downAt = SystemClock.uptimeMillis()
        downX = x
        downY = y
        movedDistance = 0f
        scrollAccumulator = 0f
        lastCentroid.set(x, y)
        twoFinger = false
        suppressSingleMove = false
        leftDown = false
        longPressFired = false
        lastMoveSentAt = 0L
        lastRemoteMoveSentAt = 0L

        if (touchMode == TouchMode.DIRECT) {
            val normalized = normalizeInto(x, y)
            inputSink?.move(normalized.x.toDouble(), normalized.y.toDouble())
            inputSink?.down(normalized.x.toDouble(), normalized.y.toDouble())
            leftDown = true
            handler.postDelayed(longPressRunnable, LONG_PRESS_MS)
        }
    }

    private fun handlePointerDown(event: MotionEvent) {
        if (ignoringLetterbox || ignoreGesture) return
        val index = event.actionIndex
        activePointers.put(event.getPointerId(index), PointF(event.getX(index), event.getY(index)))

        if (activePointers.size() == 2) {
            handler.removeCallbacks(longPressRunnable)
            if (leftDown) {
                val normalized = normalizeInto(downX, downY)
                inputSink?.up(normalized.x.toDouble(), normalized.y.toDouble())
                leftDown = false
            }
            twoFinger = true
            twoFingerStartedAt = SystemClock.uptimeMillis()
            twoFingerMoved = 0f
            suppressSingleMove = true
            scrollAccumulator = 0f
            movedDistance = 1e6f
            lastCentroid.set(centroidOfActive())
        }
    }

    private fun handleMove(event: MotionEvent) {
        if (ignoringLetterbox || ignoreGesture) return
        if (activePointers.size() == 0) return

        val rect = videoRect()
        if (rect.width() <= 0f || rect.height() <= 0f) return

        val before = PointF(centroidOfActive())
        for (index in 0 until event.pointerCount) {
            val id = event.getPointerId(index)
            if (activePointers.get(id) == null) continue
            activePointers.put(id, PointF(event.getX(index), event.getY(index)))
        }
        val after = centroidOfActive()
        val deltaX = after.x - before.x
        val deltaY = after.y - before.y
        val now = SystemClock.uptimeMillis()

        if (activePointers.size() >= 2) {
            twoFingerMoved += hypot(deltaX, deltaY)
            lastCentroid.set(after)
            if (twoFingerMoved <= touchSlop) return
            // 双指滑动 = 滚轮；手指向下拖 => dy 为负（Windows 端向下滚动）。
            scrollAccumulator += -deltaY / SCROLL_PIXELS_PER_STEP
            val steps = scrollAccumulator.roundToInt()
            if (steps != 0) {
                scrollAccumulator -= steps
                inputSink?.scroll(steps.toDouble())
            }
            return
        }

        movedDistance += hypot(deltaX, deltaY)

        if (touchMode == TouchMode.DIRECT) {
            if (!leftDown) return
            if (movedDistance > longPressSlop) handler.removeCallbacks(longPressRunnable)
            if (now - lastMoveSentAt < MOVE_THROTTLE_MS) return
            lastMoveSentAt = now
            val normalized = normalizeInto(after.x, after.y)
            inputSink?.move(normalized.x.toDouble(), normalized.y.toDouble())
        } else {
            if (suppressSingleMove) return
            if (now - lastRemoteMoveSentAt < RMOVE_THROTTLE_MS) return
            lastRemoteMoveSentAt = now
            val dx = deltaX / max(rect.width(), 1f) * TRACKPAD_SENSITIVITY
            val dy = deltaY / max(rect.height(), 1f) * TRACKPAD_SENSITIVITY
            if (kotlin.math.abs(dx) < 0.00005f && kotlin.math.abs(dy) < 0.00005f) return
            inputSink?.remoteMove(dx.toDouble(), dy.toDouble())
        }
    }

    private fun handlePointerUp(event: MotionEvent) {
        if (ignoringLetterbox) return
        val index = event.actionIndex
        activePointers.remove(event.getPointerId(index))
        handler.removeCallbacks(longPressRunnable)
        if (activePointers.size() >= 1) {
            // 双指手势中先抬起一根手指：剩余手指只用于结束手势，不再移动光标。
            suppressSingleMove = true
            movedDistance = 1e6f
            if (twoFinger) lastCentroid.set(centroidOfActive())
        }
    }

    private fun handleUp(event: MotionEvent) {
        if (ignoringLetterbox) {
            resetGestureState()
            return
        }
        handler.removeCallbacks(longPressRunnable)
        val x = event.x
        val y = event.y
        val now = SystemClock.uptimeMillis()

        if (touchMode == TouchMode.DIRECT) {
            if (leftDown && !longPressFired) {
                val normalized = normalizeInto(x, y)
                inputSink?.up(normalized.x.toDouble(), normalized.y.toDouble())
            }
        } else {
            val duration = if (twoFinger) now - twoFingerStartedAt else now - downAt
            if (twoFinger) {
                if (twoFingerMoved <= twoFingerTapSlop && duration < TWO_FINGER_TAP_MAX_MS) {
                    inputSink?.clickCurrent("right")
                }
            } else if (!suppressSingleMove && movedDistance <= tapSlop && duration < TAP_MAX_MS) {
                // 触控板轻点：在当前 Windows 光标处点击（不传坐标，避免光标跳动）。
                inputSink?.clickCurrent("left")
            }
        }
        performClick()
        resetGestureState()
    }

    private fun cancelGesture() {
        handler.removeCallbacks(longPressRunnable)
        if (leftDown && !longPressFired) {
            val normalized = normalizeInto(downX, downY)
            inputSink?.up(normalized.x.toDouble(), normalized.y.toDouble())
        }
        resetGestureState()
    }

    private fun resetGesture() {
        handler.removeCallbacks(longPressRunnable)
        resetGestureState()
    }

    private fun resetGestureState() {
        activePointers.clear()
        primaryPointerId = -1
        ignoreGesture = false
        ignoringLetterbox = false
        leftDown = false
        longPressFired = false
        twoFinger = false
        suppressSingleMove = false
        movedDistance = 0f
        twoFingerMoved = 0f
        scrollAccumulator = 0f
        downAt = 0L
        lastCentroid.set(0f, 0f)
    }

    private fun centroidOfActive(): PointF {
        if (activePointers.size() == 0) return PointF()
        var sumX = 0f
        var sumY = 0f
        for (index in 0 until activePointers.size()) {
            val point = activePointers.valueAt(index)
            sumX += point.x
            sumY += point.y
        }
        return PointF(sumX / activePointers.size(), sumY / activePointers.size())
    }

    private fun normalizeInto(x: Float, y: Float): PointF {
        val rect = videoRect()
        if (rect.width() <= 0f || rect.height() <= 0f) {
            reusablePoint.set(0.5f, 0.5f)
            return reusablePoint
        }
        val normalizedX = ((x - rect.left) / rect.width()).coerceIn(0f, 1f)
        val normalizedY = ((y - rect.top) / rect.height()).coerceIn(0f, 1f)
        reusablePoint.set(normalizedX, normalizedY)
        return reusablePoint
    }

    private val longPressRunnable = object : Runnable {
        override fun run() {
            if (!leftDown || longPressFired || ignoringLetterbox) return
            if (movedDistance > longPressSlop) return
            val normalized = normalizeInto(downX, downY)
            // 先释放左键再发右键，否则 Windows 端会一直停在左键按下状态。
            inputSink?.up(normalized.x.toDouble(), normalized.y.toDouble())
            leftDown = false
            longPressFired = true
            inputSink?.click(normalized.x.toDouble(), normalized.y.toDouble(), "right")
            performHapticFeedback(HapticFeedbackConstants.LONG_PRESS)
        }
    }

    private companion object {
        const val LONG_PRESS_MS = 650L
        const val MOVE_THROTTLE_MS = 14L
        const val RMOVE_THROTTLE_MS = 14L
        const val SCROLL_PIXELS_PER_STEP = 26f
        const val TRACKPAD_SENSITIVITY = 1.55f
        const val TAP_MAX_MS = 400L
        const val TWO_FINGER_TAP_MAX_MS = 600L
    }
}
