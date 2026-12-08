package com.padscreen.android

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.hardware.usb.UsbManager
import android.os.Bundle
import android.text.Editable
import android.text.InputFilter
import android.text.TextWatcher
import android.text.method.DigitsKeyListener
import android.view.View
import android.view.inputmethod.EditorInfo
import android.view.inputmethod.InputMethodManager
import android.widget.EditText
import android.widget.ProgressBar
import android.widget.TextView
import androidx.activity.result.contract.ActivityResultContracts
import androidx.appcompat.app.AppCompatActivity
import androidx.core.content.ContextCompat

/**
 * 连接页：填写 Windows 主机地址 + 端口 + 4 位 PIN。
 *
 * - 首次进入自动填入上次使用的地址/PIN；有保存值时自动尝试连接一次；
 * - 连接成功跳转投屏页（复用应用级 [StreamClient] 的连接）；
 * - 任何失败都停留在本页并显示中文原因。
 */
class MainActivity : AppCompatActivity(), StreamClient.Listener {

    private lateinit var prefs: Prefs
    private lateinit var client: StreamClient

    private lateinit var hostInput: EditText
    private lateinit var portInput: EditText
    private lateinit var pinInput: EditText
    private lateinit var connectButton: TextView
    private lateinit var connectProgress: ProgressBar
    private lateinit var errorText: TextView

    private var autoConnectDone = false
    private var navigating = false
    private var usbTriedOnce = false
    private var autoRetryLeft = 0
    private var usbReceiver: BroadcastReceiver? = null

    private val streamLauncher =
        registerForActivityResult(ActivityResultContracts.StartActivityForResult()) { result ->
            navigating = false
            if (result.resultCode == RESULT_OK) {
                val message = result.data?.getStringExtra(StreamActivity.EXTRA_ERROR)
                if (!message.isNullOrBlank()) {
                    showError(message)
                }
            }
            bindState()
        }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setContentView(R.layout.activity_connect)

        prefs = Prefs(this)
        client = (application as PadScreenApp).streamClient

        hostInput = findViewById(R.id.hostInput)
        portInput = findViewById(R.id.portInput)
        pinInput = findViewById(R.id.pinInput)
        connectButton = findViewById(R.id.connectButton)
        connectProgress = findViewById(R.id.connectProgress)
        errorText = findViewById(R.id.errorText)

        setupInputs()
        loadSavedValues()

        connectButton.setOnClickListener { attemptConnect() }

        registerUsbReceiver()

        if (savedInstanceState == null && !autoConnectDone) {
            autoConnectDone = true
            maybeAutoConnect()
            maybeUsbAutoConnect()
        } else {
            restoreUi()
        }
    }

    private fun registerUsbReceiver() {
        if (usbReceiver != null) return
        val receiver = object : BroadcastReceiver() {
            override fun onReceive(context: Context, intent: Intent) {
                if (intent.action == UsbManager.ACTION_USB_DEVICE_ATTACHED) {
                    maybeUsbAutoConnect()
                }
            }
        }
        usbReceiver = receiver
        val filter = IntentFilter(UsbManager.ACTION_USB_DEVICE_ATTACHED)
        ContextCompat.registerReceiver(this, receiver, filter, ContextCompat.RECEIVER_NOT_EXPORTED)
    }

    /// 插 USB 后自动尝试 127.0.0.1:8765。
    /// 需要 Windows 端已执行 `adb reverse tcp:8765 tcp:8765`（PadScreen 会自动做，
    /// 手机开启“USB 调试”即可），或手机开启 USB 网络共享。
    private fun maybeUsbAutoConnect() {
        if (usbTriedOnce) return
        if (client.state !is ConnectionState.Idle && client.state !is ConnectionState.Failed) return
        val usb = getSystemService(Context.USB_SERVICE) as? UsbManager ?: return
        if (usb.deviceList.isEmpty()) return
        usbTriedOnce = true
        autoRetryLeft = 2
        hostInput.setText("127.0.0.1")
        portInput.setText("8765")
        hostInput.postDelayed({ attemptConnect() }, 900)
    }

    override fun onStart() {
        super.onStart()
        client.listener = this
        bindState()
    }

    override fun onStop() {
        if (client.listener === this) {
            client.listener = null
        }
        super.onStop()
    }

    override fun onDestroy() {
        if (client.listener === this) {
            client.listener = null
        }
        usbReceiver?.let { runCatching { unregisterReceiver(it) } }
        usbReceiver = null
        if (isFinishing) {
            client.disconnect()
        }
        super.onDestroy()
    }

    // ---------------------------------------------------------------- 输入

    private fun setupInputs() {
        hostInput.filters = arrayOf<InputFilter>(InputFilter.LengthFilter(253))
        portInput.filters = arrayOf<InputFilter>(
            InputFilter.LengthFilter(5),
            DigitsKeyListener.getInstance("0123456789")
        )
        pinInput.filters = arrayOf<InputFilter>(
            InputFilter.LengthFilter(4),
            DigitsKeyListener.getInstance("0123456789")
        )

        hostInput.setOnEditorActionListener { _, actionId, _ ->
            if (actionId == EditorInfo.IME_ACTION_NEXT) {
                portInput.requestFocus()
                true
            } else {
                false
            }
        }
        portInput.setOnEditorActionListener { _, actionId, _ ->
            if (actionId == EditorInfo.IME_ACTION_NEXT) {
                pinInput.requestFocus()
                true
            } else {
                false
            }
        }
        pinInput.setOnEditorActionListener { _, actionId, _ ->
            if (actionId == EditorInfo.IME_ACTION_DONE) {
                attemptConnect()
                true
            } else {
                false
            }
        }

        clearErrorOnEdit(hostInput)
        clearErrorOnEdit(portInput)
        clearErrorOnEdit(pinInput)
    }

    private fun clearErrorOnEdit(input: EditText) {
        input.addTextChangedListener(object : TextWatcher {
            override fun beforeTextChanged(s: CharSequence?, start: Int, count: Int, after: Int) = Unit
            override fun onTextChanged(s: CharSequence?, start: Int, before: Int, count: Int) = Unit
            override fun afterTextChanged(s: Editable?) {
                if (errorText.visibility == View.VISIBLE) hideError()
            }
        })
    }

    private fun loadSavedValues() {
        hostInput.setText(prefs.host)
        portInput.setText(prefs.port.toString())
        pinInput.setText(prefs.pin)
    }

    private fun maybeAutoConnect() {
        restoreUi()
        if (client.state !is ConnectionState.Idle) return
        if (prefs.host.isBlank()) return
        val savedPin = pinInput.text?.toString()?.trim().orEmpty()
        if (savedPin.length != 4) return
        attemptConnect()
    }

    private fun restoreUi() {
        when (client.state) {
            is ConnectionState.Connecting -> showConnecting(true)
            is ConnectionState.Failed -> {
                showConnecting(false)
                val reason = (client.state as ConnectionState.Failed).reason
                if (reason.isNotBlank()) showError(reason)
            }
            else -> showConnecting(false)
        }
    }

    private fun attemptConnect() {
        if (client.state is ConnectionState.Connecting) return
        hideError()

        val hostText = hostInput.text?.toString()?.trim().orEmpty()
        val portText = portInput.text?.toString()?.trim().orEmpty()
        val pin = pinInput.text?.toString()?.trim()?.filter { it.isDigit() }?.take(4).orEmpty()

        when (val parsed = AddressParser.parse(hostText, portText)) {
            is AddressParser.Result.Invalid -> {
                showError(parsed.message)
                hostInput.requestFocus()
            }

            is AddressParser.Result.Ok -> {
                if (pin.length != 4) {
                    showError(getString(R.string.error_invalid_pin))
                    pinInput.requestFocus()
                    return
                }

                val address = parsed.address
                hostInput.setText(address.host)
                portInput.setText(address.port.toString())
                pinInput.setText(pin)
                prefs.host = address.host
                prefs.port = address.port
                prefs.pin = pin

                hideKeyboard()
                showConnecting(true)
                client.connect(address.host, address.port, pin, prefs.settings)
            }
        }
    }

    // ---------------------------------------------------------------- 状态

    private fun bindState() {
        when (client.state) {
            is ConnectionState.Connected -> {
                showConnecting(false)
                hideError()
                openStream()
            }
            is ConnectionState.Connecting -> showConnecting(true)
            is ConnectionState.Failed -> {
                showConnecting(false)
                val reason = (client.state as ConnectionState.Failed).reason
                if (reason.isNotBlank()) showError(reason)
            }
            is ConnectionState.Reconnecting -> showConnecting(false)
            else -> showConnecting(false)
        }
    }

    private fun openStream() {
        if (navigating || !client.isConnected) return
        navigating = true
        streamLauncher.launch(Intent(this, StreamActivity::class.java))
    }

    private fun showConnecting(connecting: Boolean) {
        connectButton.isEnabled = !connecting
        connectButton.text =
            getString(if (connecting) R.string.connect_button_busy else R.string.connect_button)
        connectProgress.visibility = if (connecting) View.VISIBLE else View.GONE
    }

    private fun showError(message: String) {
        if (message.isBlank()) return
        errorText.text = message
        errorText.visibility = View.VISIBLE
        connectProgress.visibility = View.GONE
        connectButton.isEnabled = true
        connectButton.text = getString(R.string.connect_button)
    }

    private fun hideError() {
        errorText.visibility = View.GONE
    }

    private fun hideKeyboard() {
        val manager = getSystemService(Context.INPUT_METHOD_SERVICE) as? InputMethodManager ?: return
        manager.hideSoftInputFromWindow(currentFocus?.windowToken ?: hostInput.windowToken, 0)
    }

    // ---------------------------------------------------------------- StreamClient.Listener

    override fun onStateChanged(state: ConnectionState) {
        when (state) {
            is ConnectionState.Connected -> {
                showConnecting(false)
                hideError()
                openStream()
            }
            is ConnectionState.Connecting -> showConnecting(true)
            is ConnectionState.Failed -> {
                showConnecting(false)
                if (autoRetryLeft > 0) {
                    autoRetryLeft -= 1
                    showError("连接失败，1.5 秒后自动重试…（${state.reason}）")
                    connectButton.postDelayed({ if (!client.isConnected) attemptConnect() }, 1500)
                } else {
                    showError(state.reason)
                }
            }
            is ConnectionState.Reconnecting -> showConnecting(false)
            else -> showConnecting(false)
        }
    }
}
