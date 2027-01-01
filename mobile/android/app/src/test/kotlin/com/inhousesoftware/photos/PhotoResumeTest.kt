package com.inhousesoftware.photos

import org.junit.Assert.assertEquals
import org.junit.Test

class PhotoResumeTest {
  private var starts = 0
  private var resumes = 0
  private lateinit var complete: (Boolean) -> Unit
  private val gate = PhotoResume({ starts++; complete = it }, { resumes++ })

  @Test fun attachesWhenReadyAndAgainOnLaterResume() {
    gate.resume()
    gate.resume()
    assertEquals(0, resumes)
    complete(true)
    complete(true)
    assertEquals(1, resumes)
    gate.pause()
    gate.resume()
    assertEquals(1, starts)
    assertEquals(2, resumes)
  }

  @Test fun ignoresPausedActivityUntilForegroundReturns() {
    gate.resume()
    gate.pause()
    complete(true)
    assertEquals(0, resumes)
    gate.resume()
    assertEquals(1, starts)
    assertEquals(1, resumes)
  }

  @Test fun doesNotStartAgainAfterAQuickRoundTrip() {
    gate.resume()
    gate.pause()
    gate.resume()
    assertEquals(1, starts)
    complete(true)
    assertEquals(1, resumes)
  }

  @Test fun cannotAttachToDestroyedActivity() {
    gate.resume()
    gate.destroy()
    complete(true)
    gate.resume()
    assertEquals(0, resumes)
  }

  @Test fun unavailableProviderLeavesPhotosUsable() {
    gate.resume()
    complete(false)
    gate.pause()
    gate.resume()
    assertEquals(0, resumes)
    assertEquals(1, starts)
  }
}
