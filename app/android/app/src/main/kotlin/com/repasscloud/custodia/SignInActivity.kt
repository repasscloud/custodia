package com.repasscloud.custodia

import android.app.Activity
import android.app.ActivityManager
import android.content.Intent
import android.os.Bundle

/**
 * Receives com.repasscloud.custodia://sign-in from the browser. It hands the address to the app's own task, which closes the
 * browser tab above it. MainActivity has no task affinity, for safety, so the task has to be found rather than named.
 */
class SignInActivity : Activity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val address = intent?.data?.toString()
        val app = getSystemService(ActivityManager::class.java).appTasks
            .firstOrNull { it.taskInfo.baseActivity?.className == MainActivity::class.java.name }
        if (address != null && app != null) {
            val open = Intent(this, MainActivity::class.java).putExtra(ADDRESS, address)
            app.startActivity(this, open.addFlags(Intent.FLAG_ACTIVITY_CLEAR_TOP or Intent.FLAG_ACTIVITY_SINGLE_TOP), null)
        }
        finish()
    }

    companion object {
        const val ADDRESS = "sign-in-address"
    }
}
