<script lang="ts">
  import { clickOutside } from '#lib/actions/click-outside.ts';
  import { focusTrap } from '#lib/actions/focus-trap.ts';
  import { menuButtonId } from '#lib/components/shared-components/navigation-bar/NavigationBar.svelte';
  import { mediaQueryManager } from '#lib/stores/media-query-manager.svelte.ts';
  import { sidebarStore } from '#lib/stores/sidebar.svelte.ts';
  import { onMount, type Snippet } from 'svelte';
  import { t } from 'svelte-i18n';

  interface Props {
    ariaLabel?: string;
    children?: Snippet;
  }

  let { ariaLabel, children }: Props = $props();

  const isHidden = $derived(!sidebarStore.isOpen && !mediaQueryManager.isFullSidebar);
  const isExpanded = $derived(sidebarStore.isOpen && !mediaQueryManager.isFullSidebar);

  onMount(() => {
    closeSidebar();
  });

  const closeSidebar = () => {
    if (!isExpanded) {
      return;
    }
    sidebarStore.reset();
    if (isHidden) {
      document.querySelector<HTMLButtonElement>(`#${menuButtonId}`)?.focus();
    }
  };
</script>

{#if isExpanded}
  <button
    type="button"
    class="inhouse-sidebar-scrim hidden max-md:block"
    aria-label={$t('inhouse_menu_close')}
    onclick={closeSidebar}
  ></button>
{/if}

<nav
  id="sidebar"
  aria-label={ariaLabel}
  tabindex="-1"
  class="inhouse-sidebar relative z-1 w-0 immich-scrollbar overflow-x-hidden overflow-y-auto bg-light pt-2 transition-[width] duration-150 sidebar:w-64"
  class:inhouse-sidebar-open={sidebarStore.isOpen}
  class:inhouse-sidebar-closed={!sidebarStore.isOpen}
  class:shadow-2xl={isExpanded}
  class:dark:border-e-immich-dark-gray={isExpanded}
  class:border-r={isExpanded}
  class:w-[min(100vw,16rem)]={sidebarStore.isOpen}
  data-testid="sidebar-parent"
  inert={isHidden}
  use:clickOutside={{ onOutclick: closeSidebar, onEscape: isExpanded ? closeSidebar : undefined }}
  use:focusTrap={{ active: isExpanded }}
>
  <div class="flex h-max min-h-full flex-col gap-0.5 ps-3 pe-4">
    {@render children?.()}
  </div>
</nav>

<style>
  .inhouse-sidebar {
    background: var(--photos-chrome);
    color: var(--photos-secondary);
  }
  .inhouse-sidebar :global(a) {
    min-height: 46px;
    padding-inline-start: 21px;
    padding-inline-end: 10px;
    border-radius: 99px;
    font-size: 0.94rem;
    font-weight: 500;
    color: var(--photos-secondary);
  }
  .inhouse-sidebar :global(a:hover) {
    color: var(--photos-text);
    background: var(--photos-hover);
  }
  .inhouse-sidebar :global(a[aria-current='page']) {
    color: var(--photos-on-active);
    background: var(--photos-active);
    font-weight: 575;
  }
  .inhouse-sidebar :global(a:focus-visible) {
    outline: 2px solid var(--photos-blue);
    outline-offset: -2px;
  }
  @media (prefers-reduced-motion: reduce) {
    .inhouse-sidebar {
      transition: none;
    }
  }
</style>
