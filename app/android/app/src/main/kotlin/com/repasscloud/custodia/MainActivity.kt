package com.repasscloud.custodia

import android.content.ActivityNotFoundException
import android.content.Intent
import android.net.Uri
import androidx.browser.customtabs.CustomTabsIntent
import io.flutter.embedding.android.FlutterActivity
import io.flutter.embedding.engine.FlutterEngine
import io.flutter.plugin.common.MethodChannel

class MainActivity : FlutterActivity() {
    private var waiting: MethodChannel.Result? = null

    override fun configureFlutterEngine(flutterEngine: FlutterEngine) {
        super.configureFlutterEngine(flutterEngine)
        MethodChannel(flutterEngine.dartExecutor.binaryMessenger, "custodia/sign-in").setMethodCallHandler { call, result ->
            when (call.method) {
                "open" -> {
                    finish(null)
                    try {
                        CustomTabsIntent.Builder().build().launchUrl(this, Uri.parse(call.arguments as String))
                        waiting = result
                    } catch (_: ActivityNotFoundException) {
                        result.error("browser", null, null)
                    }
                }
                "cancel" -> {
                    finish(null)
                    result.success(null)
                }
                else -> result.notImplemented()
            }
        }
    }

    private fun finish(address: String?) {
        waiting?.success(address)
        waiting = null
    }

    /** From SignInActivity. A forged address is useless: the server also wants the secret that this app kept. */
    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        intent.getStringExtra(SignInActivity.ADDRESS)?.let { finish(it) }
    }
}
