<script lang="ts">
  import { Route } from '#lib/route.ts';
  import { onMount } from 'svelte';
  import { t } from 'svelte-i18n';

  let { requestId, manual }: { requestId: string; manual: () => void } = $props();
  let code = $state('');
  let stage = $state<'opening' | 'ready' | 'waiting' | 'error'>('opening');
  // No credential is written to the URL, device storage or page markup.
  // The short-lived claim stays in the current tab until it is used or closed.
  let ticket = '';
  let expiry = 0;
  let timer: ReturnType<typeof setTimeout>;
  let deadline: ReturnType<typeof setTimeout>;
  const lifetime = new AbortController();

  async function send(method: 'claim' | 'confirm' | 'finish', fields: Record<string, string> = {}) {
    const result = await fetch('/api/auth/pairing/browser/' + method, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      mode: 'same-origin',
      redirect: 'error',
      referrerPolicy: 'no-referrer',
      cache: 'no-store',
      body: JSON.stringify({ requestId, ...fields }),
      signal: AbortSignal.any([lifetime.signal, AbortSignal.timeout(10_000)]),
    });
    if (!result.ok) {
      throw new Error('Sign-in unavailable');
    }
    return result.status === 204 ? undefined : await result.json();
  }

  function close() {
    lifetime.abort();
    clearTimeout(timer);
    clearTimeout(deadline);
    ticket = '';
    code = '';
  }
  function failed() {
    if (lifetime.signal.aborted) {
      return;
    }
    close();
    stage = 'error';
  }
  async function receive() {
    try {
      const response = await send('claim');
      expiry = Date.parse(response.expiresAt);
      if (
        !Number.isFinite(expiry) ||
        expiry <= Date.now() ||
        !/^\d{6}$/.test(response.code) ||
        !/^[\w-]{43}$/.test(response.claimToken)
      ) {
        failed();
        return;
      }
      if (lifetime.signal.aborted) {
        return;
      }
      ticket = response.claimToken;
      code = response.code;
      stage = 'ready';
      deadline = setTimeout(failed, Math.min(180_000, expiry - Date.now()));
    } catch {
      failed();
    }
  }

  async function finish() {
    if (Date.now() >= expiry || lifetime.signal.aborted) {
      failed();
      return;
    }
    try {
      const { status } = await send('finish', { claimToken: ticket });
      if (lifetime.signal.aborted) {
        return;
      }
      if (status === 'signed-in') {
        close();
        // Initialize the gallery from the browser's new HttpOnly cookie.
        location.replace(Route.photos());
        return;
      }
      if (status !== 'phone-confirmed') {
        failed();
        return;
      }
      timer = setTimeout(() => void finish(), 1650);
    } catch {
      failed();
    }
  }

  async function confirm() {
    if (stage !== 'ready') {
      return;
    }
    stage = 'waiting';
    try {
      await send('confirm', { claimToken: ticket, code });
      await finish();
    } catch {
      failed();
    }
  }
  onMount(() => {
    void receive();
    return close;
  });
</script>

<div class="verify">
  <div class="status" aria-live="polite">
    {#if stage === 'error'}
      <p role="alert" data-testid="desktop-error">{$t('inhouse_desktop_expired')}</p>
    {:else if stage === 'opening'}
      <p>{$t('loading')}…</p>
    {:else}
      <strong dir="ltr">{code.slice(0, 3)} {code.slice(3)}</strong>
      {#if stage === 'waiting'}
        <p data-testid="desktop-waiting">{$t('inhouse_desktop_waiting')}</p>
      {:else}
        <p>{$t('inhouse_desktop_prompt')}</p>
      {/if}
    {/if}
  </div>
  <div class="actions">
    <button
      class="manual"
      type="button"
      onclick={() => {
        close();
        manual();
      }}>{$t('inhouse_pair_manual')}</button
    >
    {#if stage === 'ready'}
      <button class="continue" type="button" onclick={confirm}>{$t('continue')}</button>
    {/if}
  </div>
</div>

<style>
  .status {
    min-height: 7rem;
    display: flex;
    flex-direction: column;
    justify-content: center;
    gap: 0.75rem;
    color: var(--photos-secondary);
  }
  strong {
    font-weight: 450;
    font-size: 2.75rem;
    line-height: 1.2;
    letter-spacing: 0.035em;
    color: var(--photos-text);
    font-variant-numeric: tabular-nums;
  }
  .actions {
    display: flex;
    flex-wrap: wrap;
    align-items: center;
    justify-content: space-between;
    gap: 0.5rem;
    margin-top: 2rem;
  }
  button {
    font-size: 0.94rem;
    line-height: 1.3;
    font-weight: 550;
    min-height: 44px;
    padding: 0.625rem 1.4rem;
    border-radius: 99px;
  }
  .manual {
    color: var(--photos-blue);
    padding-inline: 0.75rem;
    margin-inline-start: -0.75rem;
  }
  .manual:hover {
    background: var(--photos-hover);
  }
  .continue {
    background: var(--photos-blue);
    color: var(--photos-on-blue);
  }
  .continue:hover {
    background: var(--photos-blue-hover);
  }
  button:focus-visible {
    outline: 2px solid var(--photos-blue);
    outline-offset: 3px;
  }
</style>
