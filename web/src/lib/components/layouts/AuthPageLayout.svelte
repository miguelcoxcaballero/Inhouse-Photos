<script lang="ts">
  import InhouseBrand from '$lib/components/shared-components/InhouseBrand.svelte';
  import type { Snippet } from 'svelte';

  interface Props {
    title?: string;
    children?: Snippet;
    withHeader?: boolean;
    withBackdrop?: boolean;
    split?: boolean;
  }

  let { title, children, withHeader = true, withBackdrop = true, split = false }: Props = $props();
</script>

<section class="inhouse-auth" class:backdrop={withBackdrop}>
  <div class="inhouse-auth-card" class:split>
    {#if withHeader}
      <header>
        <InhouseBrand />
        <h1>{title}</h1>
      </header>
    {/if}
    <div class="auth-content">
      {@render children?.()}
    </div>
  </div>
</section>

<style>
  .inhouse-auth {
    min-height: 100dvh;
    padding: max(1rem, env(safe-area-inset-top)) max(1rem, env(safe-area-inset-right))
      max(1rem, env(safe-area-inset-bottom)) max(1rem, env(safe-area-inset-left));
    display: grid;
    place-items: center;
    color: var(--photos-text);
  }
  .inhouse-auth.backdrop {
    background: var(--photos-chrome);
  }
  .inhouse-auth-card {
    width: min(100%, 36rem);
    min-width: 0;
    border-radius: 28px;
    padding: 2.5rem;
    background: var(--photos-surface);
    display: grid;
    grid-template-columns: minmax(0, 1fr);
    gap: 2rem;
  }
  .auth-content {
    min-width: 0;
  }
  h1 {
    margin: 1.4rem 0 0;
    line-height: 1.18;
    font-size: clamp(1.75rem, 3.1vw, 2.25rem);
    font-weight: 425;
    letter-spacing: -0.025em;
    text-wrap: balance;
  }
  @media (min-width: 840px) {
    .inhouse-auth-card.split {
      grid-template-columns: minmax(0, 1fr) minmax(0, 1fr);
      column-gap: clamp(2rem, 5.5vw, 5rem);
      width: min(100%, 62rem);
      min-height: 22rem;
    }
    .split .auth-content {
      align-self: end;
      padding-top: 2.75rem;
    }
    .split h1 {
      margin-top: 2rem;
    }
  }
  @media (max-width: 580px) {
    .inhouse-auth.backdrop {
      background: var(--photos-surface);
    }
    .inhouse-auth {
      align-items: start;
      padding: 0;
    }
    .inhouse-auth-card {
      padding: max(2rem, env(safe-area-inset-top)) max(1.5rem, env(safe-area-inset-right)) 2rem
        max(1.5rem, env(safe-area-inset-left));
      border-radius: 0;
    }
  }
</style>
