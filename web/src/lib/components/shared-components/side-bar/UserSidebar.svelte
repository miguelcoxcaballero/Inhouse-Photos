<script lang="ts">
  import BottomInfo from '#lib/components/shared-components/side-bar/BottomInfo.svelte';
  import RecentAlbums from '#lib/components/shared-components/side-bar/RecentAlbums.svelte';
  import Sidebar from '#lib/components/sidebar/Sidebar.svelte';
  import { authManager } from '#lib/managers/auth-manager.svelte.ts';
  import { createPreloadedQuery } from '#lib/queries/client.ts';
  import { getUserConfigQuery } from '#lib/queries/config-user.query.ts';
  import { Route } from '#lib/route.ts';
  import { recentAlbumsDropdown } from '#lib/stores/preferences.store.ts';
  import { Icon, NavbarItem } from '@immich/ui';
  import {
    mdiAccount,
    mdiAccountMultiple,
    mdiAccountMultipleOutline,
    mdiAccountOutline,
    mdiArchiveArrowDown,
    mdiArchiveArrowDownOutline,
    mdiChevronDown,
    mdiChevronUp,
    mdiFolderOutline,
    mdiHeart,
    mdiHeartOutline,
    mdiImageAlbum,
    mdiImageMultiple,
    mdiImageMultipleOutline,
    mdiLink,
    mdiLock,
    mdiLockOutline,
    mdiMagnify,
    mdiMap,
    mdiMapOutline,
    mdiTagMultipleOutline,
    mdiToolbox,
    mdiToolboxOutline,
    mdiTrashCan,
    mdiTrashCanOutline,
    mdiUploadOutline,
  } from '@mdi/js';
  import { t } from 'svelte-i18n';
  import { fly } from 'svelte/transition';
  import { page } from '$app/state';

  const query = createPreloadedQuery(getUserConfigQuery);
  const config = $derived(query.data);
  let manual = $state<boolean | undefined>();
  const secondary = [
    Route.map(),
    Route.people(),
    Route.sharedLinks(),
    Route.tags(),
    Route.recentlyAdded(),
    Route.folders(),
    Route.utilities(),
    Route.archive(),
    Route.locked(),
    Route.trash(),
  ];
  const expanded = $derived(manual ?? secondary.some((path) => page.url.pathname.startsWith(path)));
</script>

<Sidebar ariaLabel={$t('primary')}>
  <NavbarItem title={$t('photos')} href={Route.photos()} icon={mdiImageMultipleOutline} activeIcon={mdiImageMultiple} />

  <NavbarItem title={$t('explore')} href={Route.explore()} icon={mdiMagnify} />

  <NavbarItem title={$t('favorites')} href={Route.favorites()} icon={mdiHeartOutline} activeIcon={mdiHeart} />

  <NavbarItem
    title={$t('albums')}
    href={Route.albums()}
    icon={{ icon: mdiImageAlbum, flipped: true }}
    bind:expanded={$recentAlbumsDropdown}
  >
    {#snippet items()}
      <span in:fly={{ y: -20 }} class="hidden md:block">
        <RecentAlbums />
      </span>
    {/snippet}
  </NavbarItem>

  <NavbarItem
    title={$t('sharing')}
    href={Route.sharing()}
    icon={mdiAccountMultipleOutline}
    activeIcon={mdiAccountMultiple}
  />

  <button
    type="button"
    class="more"
    aria-expanded={expanded}
    aria-controls="other-collections"
    onclick={() => (manual = !expanded)}
  >
    <Icon icon={expanded ? mdiChevronUp : mdiChevronDown} size="22" aria-hidden />
    <span>{$t(expanded ? 'inhouse_less' : 'inhouse_more')}</span>
  </button>
  <div id="other-collections" hidden={!expanded}>
    {#if config.map.enabled}
      <NavbarItem title={$t('map')} href={Route.map()} icon={mdiMapOutline} activeIcon={mdiMap} />
    {/if}

    {#if authManager.preferences.people.enabled && authManager.preferences.people.sidebarWeb}
      <NavbarItem title={$t('people')} href={Route.people()} icon={mdiAccountOutline} activeIcon={mdiAccount} />
    {/if}

    {#if authManager.preferences.sharedLinks.enabled && authManager.preferences.sharedLinks.sidebarWeb}
      <NavbarItem title={$t('shared_links')} href={Route.sharedLinks()} icon={mdiLink} />
    {/if}

    {#if authManager.preferences.tags.enabled && authManager.preferences.tags.sidebarWeb}
      <NavbarItem title={$t('tags')} href={Route.tags()} icon={{ icon: mdiTagMultipleOutline, flipped: true }} />
    {/if}

    {#if authManager.preferences.recentlyAdded.sidebarWeb}
      <NavbarItem
        title={$t('recently_added')}
        href={Route.recentlyAdded()}
        icon={{ icon: mdiUploadOutline, flipped: true }}
      />
    {/if}

    {#if authManager.preferences.folders.enabled && authManager.preferences.folders.sidebarWeb}
      <NavbarItem title={$t('folders')} href={Route.folders()} icon={{ icon: mdiFolderOutline, flipped: true }} />
    {/if}

    <NavbarItem title={$t('utilities')} href={Route.utilities()} icon={mdiToolboxOutline} activeIcon={mdiToolbox} />

    <NavbarItem
      title={$t('archive')}
      href={Route.archive()}
      icon={mdiArchiveArrowDownOutline}
      activeIcon={mdiArchiveArrowDown}
    />

    <NavbarItem title={$t('locked_folder')} href={Route.locked()} icon={mdiLockOutline} activeIcon={mdiLock} />

    {#if config.trash.enabled}
      <NavbarItem title={$t('trash')} href={Route.trash()} icon={mdiTrashCanOutline} activeIcon={mdiTrashCan} />
    {/if}
  </div>
  <BottomInfo showDetails={expanded} />
</Sidebar>

<style>
  .more {
    display: flex;
    align-items: center;
    min-height: 46px;
    width: 100%;
    gap: 16px;
    padding-inline: 20px;
    font-size: 0.95rem;
    font-weight: 500;
    border-radius: 99px;
    color: var(--photos-secondary);
  }
  .more:hover {
    background: var(--photos-hover);
  }
  .more:focus-visible {
    outline: 2px solid var(--photos-blue);
    outline-offset: -2px;
  }
  #other-collections[hidden] {
    display: none;
  }
</style>
