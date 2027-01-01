package org.example.photosfixture;

import android.app.Activity;
import android.app.Instrumentation;
import android.app.UiAutomation;
import android.os.Bundle;
import android.os.SystemClock;
import android.view.InputDevice;
import android.view.MotionEvent;

/** One two-finger pinch on the 1080 x 2280 disposable emulator. */
public final class Pinch extends Instrumentation {
  private final MotionEvent.PointerProperties[] fingers = new MotionEvent.PointerProperties[2];
  private final MotionEvent.PointerCoords[] positions = new MotionEvent.PointerCoords[2];
  private UiAutomation ui;
  private long startTime;

  @Override public void onCreate(Bundle args) {
    super.onCreate(args);
    start();
  }

  private void touch(int action, int count, float span) {
    for (int i = 0; i < count; i++) {
      positions[i].x = 540 + (i == 0 ? -span : span);
      positions[i].y = 1190;
    }
    MotionEvent event = MotionEvent.obtain(startTime, SystemClock.uptimeMillis(),
        action, count, fingers, positions, 0, 0, 1f, 1f, 0, 0, InputDevice.SOURCE_TOUCHSCREEN, 0);
    try {
      if (!ui.injectInputEvent(event, true)) {
        throw new IllegalStateException("Emulator rejected grid gesture");
      }
    } finally {
      event.recycle();
    }
  }

  @Override public void onStart() {
    ui = getUiAutomation(UiAutomation.FLAG_DONT_SUPPRESS_ACCESSIBILITY_SERVICES);
    for (int i = 0; i < 2; i++) {
      fingers[i] = new MotionEvent.PointerProperties();
      fingers[i].id = i;
      fingers[i].toolType = MotionEvent.TOOL_TYPE_FINGER;
      positions[i] = new MotionEvent.PointerCoords();
      positions[i].size = .12f;
      positions[i].pressure = 1;
    }
    startTime = SystemClock.uptimeMillis();
    touch(MotionEvent.ACTION_DOWN, 1, 415);
    int second = 1 << MotionEvent.ACTION_POINTER_INDEX_SHIFT;
    touch(MotionEvent.ACTION_POINTER_DOWN | second, 2, 415);
    for (int i = 1; i <= 16; i++) {
      SystemClock.sleep(20);
      touch(MotionEvent.ACTION_MOVE, 2, 415 - 24 * i);
    }
    SystemClock.sleep(60);
    touch(MotionEvent.ACTION_POINTER_UP | second, 2, 31);
    touch(MotionEvent.ACTION_UP, 1, 31);
    Bundle result = new Bundle();
    result.putString("gesture", "pinch-complete");
    finish(Activity.RESULT_OK, result);
  }
}
