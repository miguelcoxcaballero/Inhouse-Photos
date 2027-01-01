package com.inhousesoftware.photos

import android.content.Context
import android.os.Handler
import android.os.Looper
import android.util.Log
import androidx.webkit.WebViewCompat
import androidx.webkit.WebViewOutcomeReceiver
import androidx.webkit.WebViewStartUpConfig
import androidx.webkit.WebViewStartUpResult
import androidx.webkit.WebViewStartupException
import java.util.concurrent.ForkJoinPool

// The gallery does not need a browser to render its first frame. AndroidX
// moves supported WebView startup work off the UI thread. The shared
// updater still owns its WebView, all update checks, consent and installation.
internal fun preparePhotoWebView(context: Context, complete: (Boolean) -> Unit) {
  val main = Handler(Looper.getMainLooper())
  fun failed(error: Throwable) {
    Log.w("InhousePhotos", "Android System WebView is unavailable", error)
    main.post { complete(false) }
  }

  val config = WebViewStartUpConfig.Builder { task ->
    ForkJoinPool.commonPool().execute {
      // Older WebView providers can throw during class loading before
      // AndroidX is able to deliver a result to the receiver.
      try {
        task.run()
      } catch (error: RuntimeException) {
        failed(error)
      } catch (error: LinkageError) {
        failed(error)
      }
    }
  }.build()
  try {
    WebViewCompat.startUpWebView(
      context.applicationContext,
      config,
      object : WebViewOutcomeReceiver<WebViewStartUpResult, WebViewStartupException> {
        override fun onResult(result: WebViewStartUpResult) {
          complete(true)
        }

        override fun onError(error: WebViewStartupException) {
          failed(error)
        }
      },
    )
  } catch (error: RuntimeException) {
    failed(error)
  } catch (error: LinkageError) {
    failed(error)
  }
}

// All lifecycle events and the result callback are on Android's main looper.
// A late callback must never start a check in a paused or replaced activity.
internal class PhotoResume(
  private val prepare: ((Boolean) -> Unit) -> Unit,
  private val attach: () -> Unit,
) {
  private enum class State { NEW, STARTING, READY, FAILED, DESTROYED }
  private var state = State.NEW
  private var foreground = false

  fun resume() {
    if (foreground || state == State.DESTROYED) return
    foreground = true
    if (state == State.READY) {
      attach()
    } else if (state == State.NEW) {
      state = State.STARTING
      prepare { ready ->
        if (state == State.STARTING) {
          state = if (ready) State.READY else State.FAILED
          if (foreground && ready) attach()
        }
      }
    }
  }

  fun pause() { foreground = false }

  fun destroy() {
    foreground = false
    state = State.DESTROYED
  }
}
