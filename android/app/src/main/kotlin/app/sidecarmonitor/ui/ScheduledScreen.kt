package app.sidecarmonitor.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import app.sidecarmonitor.AppViewModel
import app.sidecarmonitor.data.Outbox
import app.sidecarmonitor.data.ScheduledInfo
import app.sidecarmonitor.data.ScheduledJobRow
import kotlinx.coroutines.launch

/**
 * Scheduled jobs (from Settings): work SideCar scheduled for itself on the kiosk, with the next run, repeat, where the
 * result goes and the last result. Cancel asks first and goes through the Outbox (sent when the kiosk is back).
 */
@Composable
fun ScheduledScreen(vm: AppViewModel, onBack: () -> Unit) {
    var info by remember { mutableStateOf<ScheduledInfo?>(null) }
    var error by remember { mutableStateOf<String?>(null) }
    var message by remember { mutableStateOf<String?>(null) }
    var confirm by remember { mutableStateOf<ScheduledJobRow?>(null) }
    var reload by remember { mutableStateOf(0) }
    val scope = rememberCoroutineScope()

    LaunchedEffect(reload) {
        val k = vm.kiosk
        if (k == null) error = "Not paired" else runCatching { k.scheduled() }
            .onSuccess { info = it; error = null }
            .onFailure { error = "Can't reach the kiosk" }
    }

    androidx.activity.compose.BackHandler(onBack = onBack)
    Column(Modifier.fillMaxSize()) {
        PageHeader("Scheduled jobs", onBack)
        val jobs = info?.jobs.orEmpty()
        val active = jobs.count { it.status == "active" }
        val line = when {
            info == null -> error ?: "Loading…"
            info?.available == false -> "Scheduled jobs need the assistant on the kiosk"
            active == 0 -> "Nothing scheduled"
            else -> "$active scheduled · results go to Workstream"
        }
        Text(line, Modifier.padding(horizontal = 16.dp), color = SideCarColors.Muted, fontSize = 14.sp)
        if (message != null) Text(message!!, Modifier.padding(horizontal = 16.dp, vertical = 4.dp), color = SideCarColors.Amber, fontSize = 14.sp)
        Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(12.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            if (info != null && jobs.isEmpty())
                Text("Ask SideCar to do something later, e.g. “On Sunday afternoon, check the weather for my drive to Boulder Monday night.”",
                    Modifier.padding(8.dp), color = SideCarColors.Muted)
            jobs.forEach { j ->
                Column(Modifier.fillMaxWidth().background(SideCarColors.Panel).padding(12.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
                    Text(j.title, fontSize = 17.sp, fontWeight = FontWeight.SemiBold, color = if (j.status == "active") androidx.compose.ui.graphics.Color.White else SideCarColors.Muted)
                    val whenText = when (j.status) {
                        "active" -> "Next: ${j.nextRunText ?: "—"}"
                        "cancelled" -> "Cancelled"
                        "missed" -> "Missed (the kiosk was off)"
                        else -> "Done"
                    }
                    Text(listOf(whenText, j.repeats, j.deliverText).filter { it.isNotBlank() }.joinToString(" · "), fontSize = 13.sp, color = SideCarColors.Muted)
                    if (j.originalRequest.isNotBlank()) Text("You asked: “${j.originalRequest}”", fontSize = 13.sp, color = SideCarColors.Muted)
                    if (j.lastResult.isNotBlank()) {
                        Text("Last (${j.lastRunText ?: ""}): ${j.lastResult}", fontSize = 13.sp,
                            color = if (j.lastStatus == "error" || j.lastStatus == "missed") SideCarColors.Alert else SideCarColors.Muted)
                        if (j.lastBody.isNotBlank()) Text(j.lastBody, fontSize = 14.sp)
                    }
                    if (j.status == "active")
                        Text("Cancel", Modifier.heightIn(min = 48.dp).background(SideCarColors.Steel).clickable { confirm = j }
                            .padding(horizontal = 16.dp, vertical = 12.dp), fontSize = 15.sp)
                }
            }
            Spacer(Modifier.heightIn(min = 96.dp)) // room above the mic button
        }
    }

    confirm?.let { j ->
        AlertDialog(onDismissRequest = { confirm = null },
            title = { Text("Cancel this scheduled job?") },
            text = { Text(j.title) },
            confirmButton = {
                TextButton(onClick = {
                    confirm = null
                    scope.launch {
                        val k = vm.kiosk ?: run { message = "Not paired"; return@launch }
                        val body = kotlinx.serialization.json.buildJsonObject { put("device", kotlinx.serialization.json.JsonPrimitive("phone")) }.toString()
                        val refused = Outbox.post(k, "/api/scheduled/${java.net.URLEncoder.encode(j.id, "UTF-8")}/cancel", body, "Cancel scheduled job")
                        message = refused?.let { "Couldn't cancel: $it" } ?: "Cancelled: ${j.title}"
                        if (refused == null) info = info?.let { i -> i.copy(jobs = i.jobs.map { if (it.id == j.id) it.copy(status = "cancelled") else it }) }
                        reload++
                    }
                }) { Text("Cancel job") }
            },
            dismissButton = { TextButton(onClick = { confirm = null }) { Text("Keep") } })
    }
}
