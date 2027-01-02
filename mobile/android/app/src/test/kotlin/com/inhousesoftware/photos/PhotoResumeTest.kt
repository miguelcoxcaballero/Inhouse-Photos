package com.inhousesoftware.photos

import org.junit.Assert.assertEquals
import org.junit.Assert.assertSame
import org.junit.Test

class PhotoResumeTest {
  private var scheduled = 0
  private var removed = 0
  private var attached = 0
  private lateinit var ready: Runnable
  private val gate = PhotoResume(
    { scheduled++; ready = it },
    { assertSame(ready, it); removed++ },
    { attached++ },
  )

  @Test fun attachesWhenReadyAndAgainOnLaterResume() {
    gate.resume()
    gate.resume()
    assertEquals(0, attached)
    ready.run()
    ready.run()
    assertEquals(1, attached)
    gate.pause()
    gate.resume()
    gate.destroy()
    assertEquals(1, scheduled)
    assertEquals(2, attached)
    assertEquals(0, removed)
  }

  @Test fun ignoresPausedActivityUntilForegroundReturns() {
    gate.resume()
    gate.pause()
    ready.run()
    assertEquals(0, attached)
    gate.resume()
    assertEquals(1, scheduled)
    assertEquals(1, attached)
  }

  @Test fun doesNotStartAgainAfterAQuickRoundTrip() {
    gate.resume()
    gate.pause()
    gate.resume()
    assertEquals(1, scheduled)
    ready.run()
    assertEquals(1, attached)
  }

  @Test fun removesTheCallbackAndIgnoresLateResultsWhenDestroyed() {
    gate.resume()
    gate.destroy()
    gate.destroy()
    ready.run()
    gate.resume()
    assertEquals(1, removed)
    assertEquals(0, attached)
  }

  @Test fun ignoresDestructionBeforeFirstResume() {
    gate.pause()
    gate.destroy()
    gate.resume()
    assertEquals(0, scheduled)
    assertEquals(0, removed)
    assertEquals(0, attached)
  }
}
