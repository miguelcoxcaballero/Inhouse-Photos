<script lang="ts">
  import { featureFlagsManager } from '#lib/managers/feature-flags-manager.svelte.ts';
  import { Route } from '#lib/route.ts';
  import { sidebarStore } from '#lib/stores/sidebar.svelte.ts';
  import { Icon } from '@immich/ui';
  import { mdiImageAlbum, mdiImageMultiple, mdiImageMultipleOutline, mdiMagnify, mdiViewGridOutline } from '@mdi/js';
  import { t } from 'svelte-i18n';
  import { page } from '$app/state';

  const isPhotos = $derived(page.url.pathname === Route.photos() || page.url.pathname.startsWith('/photos/'));
  const isSearch = $derived(page.url.pathname.startsWith(Route.search()));
  const isAlbums = $derived(page.url.pathname.startsWith(Route.albums()));
</script>

<nav class="mobile-navigation" class:drawer-open={sidebarStore.isOpen} aria-label={$t('primary')}>
  <a class:active={isPhotos} href={Route.photos()} data-sveltekit-preload-data="hover">
    <Icon icon={isPhotos ? mdiImageMultiple : mdiImageMultipleOutline} size="24" />
    <span>{$t('photos')}</span>
  </a>

  {#if featureFlagsManager.value.search}
    <a class:active={isSearch} href={Route.search()} data-sveltekit-preload-data="hover">
      <Icon icon={mdiMagnify} size="24" />
      <span>{$t('search')}</span>
    </a>
  {/if}

  <a class:active={isAlbums} href={Route.albums()} data-sveltekit-preload-data="hover">
    <Icon icon={mdiImageAlbum} size="24" />
    <span>{$t('albums')}</span>
  </a>

  <button type="button" class:active={sidebarStore.isOpen} onclick={() => sidebarStore.toggle()}>
    <Icon icon={mdiViewGridOutline} size="24" />
    <span>{$t('library')}</span>
  </button>
</nav>

<style>
  .mobile-navigation {
    display: none;
    position: fixed;
    z-index: 40;
    inset-inline: 0;
    bottom: 0;
    grid-auto-flow: column;
    grid-auto-columns: minmax(0, 1fr);
    min-height: 74px;
    padding: 6px env(safe-area-inset-right) calc(0.5rem + env(safe-area-inset-bottom)) env(safe-area-inset-left);
    background: var(--photos-chrome);
    color: var(--photos-secondary);
  }
  a,
  button {
    min-width: 0;
    min-height: 60px;
    display: grid;
    grid-template-rows: 32px auto;
    gap: 4px;
    align-content: center;
    justify-items: center;
    align-items: center;
    font-weight: 500;
    line-height: 1.3;
    font-size: 0.75rem;
    color: inherit;
    text-decoration: none;
    text-align: center;
    overflow-wrap: anywhere;
  }
  .mobile-navigation :global(svg) {
    width: 60px;
    height: 32px;
    padding: 4px 18px;
    border-radius: 100px;
  }
  .active {
    font-weight: 650;
    color: var(--photos-text);
  }
  .active :global(svg) {
    background: var(--photos-active);
    color: var(--photos-on-active);
  }
  a:focus-visible,
  button:focus-visible {
    outline: 2px solid var(--photos-blue);
    outline-offset: -2px;
    border-radius: 18px;
  }
  @media (max-width: 767px) {
    .mobile-navigation:not(.drawer-open) {
      display: grid;
    }
  }
  @media (max-height: 400px) and (max-width: 767px) {
    .mobile-navigation {
      min-height: 52px;
      padding-block: 4px;
    }
    a,
    button {
      min-height: 44px;
      display: flex;
      justify-content: center;
    }
    a > span,
    button > span {
      position: absolute;
      width: 1px;
      height: 1px;
      overflow: hidden;
      clip-path: inset(50%);
    }
  }
</style>
