package com.padscreen.android

import androidx.activity.viewModels
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.os.BatteryManager
import android.os.Bundle
import android.os.SystemClock
import android.provider.Settings
import android.text.InputFilter
import android.text.method.DigitsKeyListener
import android.view.View
import android.view.inputmethod.EditorInfo
import android.view.inputmethod.InputMethodManager
import android.widget.CheckBox
import android.widget.EditText
import android.widget.TextView
import android.widget.Toast
import androidx.activity.result.contract.ActivityResultContracts
import androidx.appcompat.app.AppCompatActivity
import androidx.core.view.ViewCompat
import androidx.core.view.WindowCompat
import androidx.core.view.WindowInsetsCompat
import androidx.core.view.isVisible
import androidx.core.widget.doAfterTextChanged
import androidx.lifecycle.lifecycleScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch

/** The foreground connection screen owns discovery. Only StreamClient owns the live socket. */
class MainActivity : AppCompatActivity(), StreamClient.Listener {
    private lateinit var prefs: Prefs
    private lateinit var client: StreamClient
    private lateinit var host: EditText
    private lateinit var port: EditText
    private lateinit var pin: EditText
    private lateinit var connect: TextView
    private lateinit var status: TextView
    private lateinit var detail: TextView
    private lateinit var error: TextView
    private lateinit var remember: CheckBox
    private lateinit var usbTab: TextView
    private lateinit var manualTab: TextView
    private lateinit var tether: TextView

    private var watching: Job? = null
    private var foreground = false
    private var navigating = false
    private var wired = true
    private val rotationDraft by viewModels<ConnectionDraft>()
    private var editing = false
    private var filling = false
    private var allowAuto = true
    private var startupWifi = false
    private var found: WiredTarget? = null
    private var shownMode: WiredMode? = null
    private var savedNetworkPin = ""
    private var suppressUntilDetached = false
    private var wasAttached = false
    private var detachChecks = 0
    private var userRequested = false
    private var connectWhenReady = false
    private var keepError = false

    private val streamLauncher =
        registerForActivityResult(ActivityResultContracts.StartActivityForResult()) { result ->
            navigating = false
            allowAuto = false
            suppressUntilDetached = true
            wasAttached = wired
            userRequested = false
            if (result.resultCode == RESULT_OK) {
                result.data?.getStringExtra(StreamActivity.EXTRA_ERROR)?.let {
                    keepError = true
                    showError(it)
                }
            }
            if (wired) {
                found = null
                fillPin("")
                editing = false
                watch()
            } else {
                fillPin(prefs.pin)
            }
        }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        WindowCompat.setDecorFitsSystemWindows(window, false)
        setContentView(R.layout.activity_connect)
        findViewById<TextView>(R.id.languageButton).bindLanguagePicker()
        ViewCompat.setOnApplyWindowInsetsListener(findViewById(R.id.connectRoot)) { view, insets ->
            val sys = insets.getInsets(WindowInsetsCompat.Type.systemBars() or
                WindowInsetsCompat.Type.displayCutout() or WindowInsetsCompat.Type.ime())
            view.setPadding(sys.left, sys.top, sys.right, sys.bottom)
            insets
        }
        prefs = Prefs(this)
        client = (application as PadScreenApp).streamClient
        host = findViewById(R.id.hostInput)
        port = findViewById(R.id.portInput)
        pin = findViewById(R.id.pinInput)
        connect = findViewById(R.id.connectButton)
        error = findViewById(R.id.errorText)
        status = findViewById(R.id.wireStatus)
        detail = findViewById(R.id.wireDetail)
        remember = findViewById(R.id.rememberWire)
        usbTab = findViewById(R.id.wireTab)
        manualTab = findViewById(R.id.manualTab)
        tether = findViewById(R.id.openTether)

        host.filters = arrayOf(InputFilter.LengthFilter(253))
        port.keyListener = DigitsKeyListener.getInstance("0123456789")
        pin.filters = arrayOf(InputFilter.LengthFilter(4))
        savedNetworkPin = prefs.pin
        startupWifi = savedInstanceState == null && !prefs.lastWired &&
            prefs.host.isNotBlank() && prefs.host != "127.0.0.1" && prefs.pin.length == 4
        suppressUntilDetached = savedInstanceState?.getBoolean("suppress") ?: false
        wasAttached = savedInstanceState?.getBoolean("attached") ?: false
        allowAuto = savedInstanceState?.getBoolean("allowAuto") ?: true
        navigating = savedInstanceState?.getBoolean("stream") ?: false
        select(savedInstanceState?.getBoolean("wired") ?: true)
        rotationDraft.pin?.let {
            fillPin(it)
            editing = rotationDraft.wasEditing
            rotationDraft.pin = null
        }
        remember.isChecked = prefs.rememberWired
        usbTab.setOnClickListener { changeMode(true) }
        manualTab.setOnClickListener { changeMode(false) }
        tether.setOnClickListener { openTetherSettings() }
        remember.setOnCheckedChangeListener { _, checked ->
            prefs.rememberWired = checked
            if (!checked) {
                allowAuto = false
                if (!editing) fillPin("")
            }
        }
        connect.setOnClickListener { submit() }
        pin.setOnEditorActionListener { _, action, _ ->
            if (action == EditorInfo.IME_ACTION_DONE) { submit(); true } else false
        }
        port.setOnEditorActionListener { _, action, _ ->
            if (action == EditorInfo.IME_ACTION_NEXT) { pin.requestFocus(); true } else false
        }
        host.doAfterTextChanged {
            if (!filling && !wired) {
                hideError()
                if (host.text.toString() != prefs.host && pin.text.toString() == savedNetworkPin) fillPin("")
            }
        }
        pin.doAfterTextChanged {
            if (!filling) {
                editing = true
                connectWhenReady = false
                allowAuto = false
                startupWifi = false
                hideError()
            }
        }
        port.doAfterTextChanged {
            if (!filling) {
                hideError()
                startupWifi = false
                if (wired) {
                    found = null
                    allowAuto = false
                    userRequested = false
                    watch(debounce = true)
                }
            }
        }
    }

    override fun onSaveInstanceState(outState: Bundle) {
        // Preserve an unfinished PIN only in memory. Do not write it to the saved-state bundle.
        if (::pin.isInitialized) {
            rotationDraft.pin = pin.text.toString()
            rotationDraft.wasEditing = editing
        }
        outState.putBoolean("wired", wired)
        outState.putBoolean("stream", navigating)
        outState.putBoolean("suppress", suppressUntilDetached)
        outState.putBoolean("attached", wasAttached)
        outState.putBoolean("allowAuto", allowAuto)
        super.onSaveInstanceState(outState)
    }

    override fun onResume() {
        super.onResume()
        rotationDraft.pin = null
        foreground = true
        client.listener = this
        if (navigating && client.state is ConnectionState.Idle) navigating = false
        onStateChanged(client.state)
        watch()
    }

    override fun onPause() {
        foreground = false
        stopWatch()
        if (client.listener === this) client.listener = null
        super.onPause()
    }

    override fun onDestroy() {
        stopWatch()
        if (isFinishing && !navigating) client.disconnect()
        super.onDestroy()
    }

    private fun select(usb: Boolean) {
        wired = usb
        usbTab.isSelected = usb
        manualTab.isSelected = !usb
        host.isVisible = !usb
        findViewById<View>(R.id.hostLabel).isVisible = !usb
        findViewById<View>(R.id.portHint).isVisible = usb
        remember.isVisible = usb
        tether.isVisible = usb
        findViewById<TextView>(R.id.connectionNotes).setText(
            if (usb) R.string.wire_trust else R.string.connection_hint
        )
        filling = true
        host.setText(prefs.host)
        port.setText((if (usb) prefs.wiredPort else prefs.port).toString())
        filling = false
        fillPin(if (usb) "" else prefs.pin)
        editing = false
        shownMode = null
        found = null
        busy(false)
        if (usb) waiting() else describe(R.string.manual_status, R.string.manual_help)
    }

    private fun changeMode(usb: Boolean) {
        if (client.isConnected || navigating) return
        stopWatch()
        if (client.state is ConnectionState.Connecting) client.disconnect()
        startupWifi = false
        allowAuto = usb
        suppressUntilDetached = false
        userRequested = false
        connectWhenReady = false
        hideError()
        if (wired != usb) select(usb)
        watch()
    }

    private fun openTetherSettings() {
        connectWhenReady = editing && pin.text.length == 4
        userRequested = false
        startupWifi = false
        suppressUntilDetached = false
        allowAuto = !editing
        found = null
        hideError()
        val screens = listOf(
            Intent("android.settings.TETHER_SETTINGS").setPackage("com.android.settings"),
            Intent().setClassName("com.android.settings", "com.android.settings.Settings\$TetherSettingsActivity"),
            Intent().setClassName("com.android.settings", "com.android.settings.TetherSettings"),
            Intent(Settings.ACTION_WIRELESS_SETTINGS),
            Intent(Settings.ACTION_SETTINGS)
        )
        for (intent in screens) {
            try {
                startActivity(intent)
                if (intent.action == Settings.ACTION_WIRELESS_SETTINGS || intent.action == Settings.ACTION_SETTINGS) {
                    Toast.makeText(this, R.string.tether_missing, Toast.LENGTH_LONG).show()
                }
                return
            } catch (_: android.content.ActivityNotFoundException) {
                // The actual settings component varies by vendor.
            } catch (_: SecurityException) {
                // Some vendors only export the general network settings.
            }
        }
        showError(getString(R.string.tether_missing))
    }

    private fun stopWatch() {
        watching?.cancel()
        watching = null
    }

    /** The battery flag is only a hint. It must never gate network discovery. */
    private fun usbPower(): Boolean = runCatching {
        val power = registerReceiver(null, IntentFilter(Intent.ACTION_BATTERY_CHANGED))
        power?.getIntExtra(BatteryManager.EXTRA_PLUGGED, 0) == BatteryManager.BATTERY_PLUGGED_USB
    }.getOrDefault(false)

    private fun waiting() {
        describe(if (usbPower()) R.string.wire_plugged else R.string.wire_waiting, R.string.wire_help)
    }

    private fun describe(title: Int, body: Int) {
        val headline = getString(title)
        if (status.text.toString() != headline) status.text = headline
        detail.setText(body)
    }

    private fun canSearch() = foreground && !navigating && wired && !isFinishing &&
        (client.state is ConnectionState.Idle || client.state is ConnectionState.Failed)

    private fun enteredPort(): Int? =
        port.text.toString().trim().ifBlank { AddressParser.DEFAULT_PORT.toString() }
            .toIntOrNull()?.takeIf { it in 1..65535 }

    private fun watch(debounce: Boolean = false) {
        stopWatch()
        if (!canSearch()) return
        watching = lifecycleScope.launch {
            if (debounce) delay(600)
            val number = enteredPort() ?: run { showError(getString(R.string.error_port)); return@launch }
            var searched: List<UsbLink> = emptyList()
            var nextPass = 0L
            var pass = 0
            while (isActive && canSearch()) {
                val links = WiredDiscovery.links()
                if (searched != links) {
                    searched = links
                    pass = 0
                    nextPass = 0L
                }
                var match = found?.takeIf { candidate ->
                    candidate.port == number && (candidate.link in links ||
                        (candidate.link == null && links.isEmpty())) && WiredDiscovery.confirm(candidate)
                }
                if (match == null && found != null) {
                    found = null
                    nextPass = 0L
                    if (!editing) fillPin("")
                }
                if (links.isNotEmpty()) {
                    startupWifi = false
                    if (match == null && SystemClock.elapsedRealtime() >= nextPass) {
                        describe(R.string.wire_checking, R.string.wire_scanning)
                        for (link in links) {
                            match = WiredDiscovery.tether(link, number, prefs.tetherHost)
                            if (match != null) break
                        }
                        // Briefly retry while Windows is acquiring a lease, then back off.
                        nextPass = SystemClock.elapsedRealtime() + when (++pass) {
                            1 -> 1_200L
                            2 -> 5_000L
                            else -> 20_000L
                        }
                    }
                } else if (match == null) {
                    // Windows may take several seconds to set up adb reverse after plug-in.
                    match = WiredDiscovery.adb(number)
                }
                if (!isActive || !canSearch()) return@launch
                if (match == null && links.isEmpty()) {
                    if (wasAttached && ++detachChecks >= 2) {
                        wasAttached = false
                        suppressUntilDetached = false
                        allowAuto = !editing
                        shownMode = null
                    }
                    waiting()
                    if (startupWifi && !usbPower()) {
                        delay(1_500)
                        if (startupWifi && !editing && WiredDiscovery.links().isEmpty() &&
                            WiredDiscovery.adb(number) == null && !usbPower()) {
                            startupWifi = false
                            select(false)
                            submitManual()
                            return@launch
                        }
                    }
                    if (userRequested) {
                        // Only a deliberate tap can launch Settings. Returning from it
                        // must never enter a loop if sharing remains off.
                        openTetherSettings()
                    }
                } else {
                    detachChecks = 0
                    wasAttached = true
                    startupWifi = false
                    if (match == null) {
                        describe(R.string.wire_missing, R.string.wire_retry_hint)
                    } else {
                        showMatch(match)
                    }
                }
                delay(if (found == null) 1_400L else 2_500L)
            }
        }
    }

    private fun showMatch(target: WiredTarget) {
        if (found == target && !userRequested) return
        if (shownMode != null && shownMode != target.mode) {
            editing = false
            fillPin("")
        }
        shownMode = target.mode
        found = target
        if (!keepError) hideError()
        status.text = getString(R.string.wire_found, target.label(this@MainActivity), target.host)
        detail.setText(R.string.wire_pair)
        val saved = prefs.wiredPin(target.mode, target.port)
        if (!editing && remember.isChecked) {
            fillPin(saved)
        }
        val requested = userRequested || connectWhenReady
        connectWhenReady = false
        userRequested = false
        if (requested || (allowAuto && !suppressUntilDetached && !editing &&
                remember.isChecked && saved.length == 4 && pin.text.toString() == saved)) {
            connectWire(target)
        }
    }

    private fun fillPin(value: String) {
        filling = true
        pin.setText(value)
        pin.setSelection(pin.length())
        filling = false
    }

    private fun submittedPin(): String? {
        val value = pin.text.toString()
        if (value.length == 4 && value.all { it in '0'..'9' }) return value
        showError(getString(R.string.error_invalid_pin))
        pin.requestFocus()
        return null
    }

    private fun submit() {
        if (!foreground || navigating || client.state is ConnectionState.Connecting) return
        hideError()
        startupWifi = false
        if (!wired) {
            submitManual()
            return
        }
        if (enteredPort() == null) {
            showError(getString(R.string.error_port))
            return
        }
        // Confirm again even for a visible match. A cable may just have been moved.
        userRequested = true
        suppressUntilDetached = false
        watch()
    }

    private fun connectWire(target: WiredTarget) {
        val value = submittedPin() ?: return
        stopWatch()
        allowAuto = false
        hideError()
        hideKeyboard()
        detail.setText(R.string.wire_ready)
        client.connect(target.host, target.port, value, prefs.settings, target, remember.isChecked)
    }

    private fun submitManual() {
        val parsed = AddressParser.parse(host.text.toString(), port.text.toString())
        if (parsed is AddressParser.Result.Invalid) {
            showError(getString(parsed.problem.messageId()))
            host.requestFocus()
            return
        }
        val address = (parsed as AddressParser.Result.Ok).address
        val value = submittedPin() ?: return
        stopWatch()
        hideError()
        hideKeyboard()
        allowAuto = false
        client.connect(address.host, address.port, value, prefs.settings)
    }

    private fun hideError() {
        keepError = false
        error.isVisible = false
    }
    private fun showError(message: String) {
        if (message.isBlank()) return
        error.text = message
        error.isVisible = true
    }

    private fun busy(active: Boolean) {
        connect.isEnabled = !active
        host.isEnabled = !active
        port.isEnabled = !active
        pin.isEnabled = !active
        remember.isEnabled = !active
        tether.isEnabled = !active
        findViewById<View>(R.id.connectProgress).isVisible = active
        connect.setText(when {
            active -> R.string.connect_button_busy
            wired -> R.string.wire_connect
            else -> R.string.connect_button
        })
    }

    private fun hideKeyboard() {
        val manager = getSystemService(Context.INPUT_METHOD_SERVICE) as? InputMethodManager
        manager?.hideSoftInputFromWindow(pin.windowToken, 0)
    }

    override fun onStateChanged(state: ConnectionState) {
        busy(state is ConnectionState.Connecting)
        when (state) {
            ConnectionState.Connected -> {
                stopWatch()
                if (!foreground || navigating || isFinishing) return
                navigating = true
                hideError()
                streamLauncher.launch(Intent(this, StreamActivity::class.java))
            }
            is ConnectionState.Failed -> {
                userRequested = false
                connectWhenReady = false
                keepError = true
                allowAuto = false
                if (client.rejectedPin) {
                    fillPin("")
                    editing = false
                    pin.requestFocus()
                }
                if (wired && found != null) detail.setText(R.string.wire_pair)
                showError(state.reason)
                if (wired) watch()
            }
            else -> Unit
        }
    }
}
