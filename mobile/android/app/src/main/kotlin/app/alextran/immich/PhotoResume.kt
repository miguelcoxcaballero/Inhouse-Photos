package com.inhousesoftware.photos

// Only the first automatic check waits. Later foreground events reach the
// existing updater immediately, with its normal consent and snooze handling.
internal class PhotoResume(
  private val schedule: (Runnable) -> Unit,
  private val remove: (Runnable) -> Unit,
  private val attach: () -> Unit,
) {
  private enum class State { NEW, WAITING, READY, DESTROYED }
  private var state = State.NEW
  private var foreground = false

  private val ready = Runnable {
    if (state == State.WAITING) {
      state = State.READY
      if (foreground) attach()
    }
  }

  fun resume() {
    if (foreground || state == State.DESTROYED) return
    foreground = true
    if (state == State.READY) {
      attach()
    } else if (state == State.NEW) {
      state = State.WAITING
      schedule(ready)
    }
  }

  fun pause() { foreground = false }

  fun destroy() {
    foreground = false
    val pending = state == State.WAITING
    state = State.DESTROYED
    if (pending) remove(ready)
  }
}
