<script lang="ts" module>
  export const menuButtonId = 'top-menu-button';
</script>

<script lang="ts">
  import { page } from '$app/state';
  import { clickOutside } from '$lib/actions/click-outside';
  import NotificationPanel from '$lib/components/shared-components/navigation-bar/NotificationPanel.svelte';
  import SearchBar from '$lib/components/shared-components/search-bar/SearchBar.svelte';
  import InhouseBrand from '$lib/components/shared-components/InhouseBrand.svelte';
  import SkipLink from '$lib/elements/SkipLink.svelte';
  import { authManager } from '$lib/managers/auth-manager.svelte';
  import { featureFlagsManager } from '$lib/managers/feature-flags-manager.svelte';
  import { Route } from '$lib/route';
  import { getGlobalActions } from '$lib/services/app.service';
  import { notificationManager } from '$lib/stores/notification-manager.svelte';
  import { sidebarStore } from '$lib/stores/sidebar.svelte';
  import { ActionButton, Button, IconButton } from '@immich/ui';
  import { mdiBellBadge, mdiBellOutline, mdiMenu, mdiTrayArrowUp } from '@mdi/js';
  import { onMount } from 'svelte';
  import { t } from 'svelte-i18n';
  import ThemeButton from '../ThemeButton.svelte';
  import UserAvatar from '../UserAvatar.svelte';
  import AccountInfoPanel from './AccountInfoPanel.svelte';

  type Props = {
    onUploadClick?: () => void;
    // TODO: remove once this is only used in <AppShellHeader>
    noBorder?: boolean;
  };

  let { onUploadClick, noBorder = false }: Props = $props();

  let shouldShowAccountInfoPanel = $state(false);
  let shouldShowNotificationPanel = $state(false);
  let innerWidth: number = $state(0);
  const hasUnreadNotifications = $derived(notificationManager.notifications.length > 0);

  onMount(async () => {
    try {
      await notificationManager.refresh();
    } catch (error) {
      console.error('Failed to load notifications on mount', error);
    }
  });

  const { Cast } = $derived(getGlobalActions($t));
</script>

<svelte:window bind:innerWidth />

<nav id="dashboard-navbar" class="inhouse-topbar h-(--navbar-height) w-full text-sm max-md:h-(--navbar-height-md)">
  <SkipLink text={$t('skip_to_content')} />
  <div
    class="grid h-full grid-cols-[17.5rem_minmax(0,1fr)] items-center py-2 sidebar:grid-cols-[--spacing(64)_auto] {noBorder
      ? ''
      : 'border-b'}"
  >
    <div class="mx-4 flex flex-row items-center gap-1 max-md:mx-3">
      <IconButton
        id={menuButtonId}
        shape="round"
        color="secondary"
        variant="ghost"
        size="medium"
        aria-label={$t('main_menu')}
        icon={mdiMenu}
        onclick={() => {
          sidebarStore.toggle();
        }}
        onmousedown={(event: MouseEvent) => {
          if (sidebarStore.isOpen) {
            // stops event from reaching the default handler when clicking outside of the sidebar
            event.stopPropagation();
          }
        }}
        class="shrink-0 max-md:hidden sidebar:hidden"
      />
      <a data-sveltekit-preload-data="hover" href={Route.photos()} aria-label="Inhouse Photos">
        <InhouseBrand />
      </a>
    </div>
    <div class="flex min-w-0 justify-between gap-4 pe-5 max-md:pe-3 lg:gap-8">
      <div class="hidden w-full max-w-3xl flex-1 md:block tall:ps-0">
        {#if featureFlagsManager.value.search}
          <SearchBar grayTheme={true} />
        {/if}
      </div>

      <section class="flex w-full place-items-center justify-end gap-1 sm:w-auto md:gap-2">
        {#if !page.url.pathname.includes('/admin') && onUploadClick}
          <Button
            leadingIcon={mdiTrayArrowUp}
            onclick={onUploadClick}
            class="add-media hidden lg:flex"
            shape="round"
            variant="ghost"
            size="medium"
            color="secondary"
            >{$t('upload')}
          </Button>
          <IconButton
            color="secondary"
            shape="round"
            variant="ghost"
            size="medium"
            onclick={onUploadClick}
            title={$t('upload')}
            aria-label={$t('upload')}
            icon={mdiTrayArrowUp}
            class="lg:hidden"
          />
        {/if}

        <div class="max-md:hidden"><ThemeButton /></div>

        <div
          class="max-md:hidden"
          use:clickOutside={{
            onOutclick: () => (shouldShowNotificationPanel = false),
            onEscape: () => (shouldShowNotificationPanel = false),
          }}
        >
          <div class="relative">
            <IconButton
              shape="round"
              color={hasUnreadNotifications ? 'primary' : 'secondary'}
              variant="ghost"
              size="medium"
              icon={hasUnreadNotifications ? mdiBellBadge : mdiBellOutline}
              onclick={() => (shouldShowNotificationPanel = !shouldShowNotificationPanel)}
              aria-label={$t('notifications')}
            />

            {#if hasUnreadNotifications}
              <div
                class="pointer-events-none absolute top-0 right-1 flex size-5 items-center justify-center rounded-full border bg-primary text-[10px] font-bold text-light"
              >
                {notificationManager.notifications.length}
              </div>
            {/if}
          </div>

          {#if shouldShowNotificationPanel}
            <NotificationPanel />
          {/if}
        </div>

        <div class="max-md:hidden"><ActionButton action={Cast} /></div>

        <div
          use:clickOutside={{
            onOutclick: () => (shouldShowAccountInfoPanel = false),
            onEscape: () => (shouldShowAccountInfoPanel = false),
          }}
        >
          <button
            type="button"
            class="flex ps-2"
            onclick={() => (shouldShowAccountInfoPanel = !shouldShowAccountInfoPanel)}
            aria-expanded={shouldShowAccountInfoPanel}
            title={authManager.user.email.endsWith('@inhouse.invalid')
              ? authManager.user.name
              : authManager.user.name + ' (' + authManager.user.email + ')'}
          >
            {#key authManager.user}
              <UserAvatar user={authManager.user} size="md" noTitle interactive />
            {/key}
          </button>

          {#if shouldShowAccountInfoPanel}
            <AccountInfoPanel onClose={() => (shouldShowAccountInfoPanel = false)} />
          {/if}
        </div>
      </section>
    </div>
  </div>
</nav>

<style>
  .inhouse-topbar {
    position: relative;
    z-index: 30;
    background: var(--photos-chrome);
    color: var(--photos-secondary);
  }
  .inhouse-topbar > div {
    border-color: transparent;
  }
  .inhouse-topbar :global(.add-media) {
    min-height: 44px;
    padding-inline: 18px;
    font-size: 0.95rem;
    color: var(--photos-text);
    background: var(--photos-surface);
  }
  .inhouse-topbar :global(.add-media:hover) {
    background: var(--photos-hover);
  }
  .inhouse-topbar :global(figure) {
    border: 0;
    box-shadow: none;
    outline: 0 solid transparent;
  }
  .inhouse-topbar button:hover :global(figure) {
    outline: 4px solid var(--photos-hover);
  }
  .inhouse-topbar a {
    display: flex;
    align-items: center;
  }
  @media (max-width: 767px) {
    .inhouse-topbar > div {
      grid-template-columns: minmax(0, 1fr) auto;
      padding-top: env(safe-area-inset-top);
    }
    .inhouse-topbar {
      background: var(--photos-surface);
    }
  }
</style>
