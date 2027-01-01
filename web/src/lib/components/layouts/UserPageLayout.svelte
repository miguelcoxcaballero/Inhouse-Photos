<script lang="ts" module>
  export const headerId = 'user-page-header';
</script>

<script lang="ts">
  import { useActions, type ActionArray } from '$lib/actions/use-actions';
  import NavigationBar from '$lib/components/shared-components/navigation-bar/NavigationBar.svelte';
  import MobileGlassNavigation from '$lib/components/shared-components/navigation-bar/MobileGlassNavigation.svelte';
  import UserSidebar from '$lib/components/shared-components/side-bar/UserSidebar.svelte';
  import type { HeaderButtonActionItem } from '$lib/types';
  import { openFileUploadDialog } from '$lib/utils/file-uploader';
  import { Button, ContextMenuButton, HStack, isMenuItemType, type MenuItemType } from '@immich/ui';
  import type { Snippet } from 'svelte';
  import { t } from 'svelte-i18n';

  interface Props {
    hideNavbar?: boolean;
    title?: string | undefined;
    description?: string | undefined;
    scrollbar?: boolean;
    use?: ActionArray;
    actions?: Array<HeaderButtonActionItem | MenuItemType>;
    sidebar?: Snippet;
    buttons?: Snippet;
    children?: Snippet;
  }

  let {
    hideNavbar = false,
    title = undefined,
    description = undefined,
    scrollbar = true,
    use = [],
    actions = [],
    sidebar,
    buttons,
    children,
  }: Props = $props();

  const enabledActions = $derived(
    actions
      .filter((action): action is HeaderButtonActionItem => !isMenuItemType(action))
      .filter((action) => action.$if?.() ?? true),
  );

  let scrollbarClass = $derived(scrollbar ? 'immich-scrollbar' : 'scrollbar-hidden');
  let hasTitleClass = $derived(title ? 'top-16 h-[calc(100%-(--spacing(16)))]' : 'top-0 h-full');
</script>

<header>
  {#if !hideNavbar}
    <NavigationBar onUploadClick={() => openFileUploadDialog()} />
  {/if}
</header>
<div
  tabindex="-1"
  class="library-layout relative z-0 grid grid-cols-[--spacing(0)_auto] overflow-hidden sidebar:grid-cols-[--spacing(64)_auto]
    {hideNavbar ? 'h-dvh' : 'h-[calc(100dvh-var(--navbar-height))] max-md:h-[calc(100dvh-var(--navbar-height-md))]'}
    {hideNavbar ? 'pt-(--navbar-height)' : ''}
    {hideNavbar ? 'max-md:pt-(--navbar-height-md)' : ''}"
>
  {#if sidebar}
    {@render sidebar()}
  {:else}
    <UserSidebar />
  {/if}

  <main class="library-surface relative col-start-2 min-w-0">
    <div
      class="inhouse-page-scroll {scrollbarClass} absolute {hasTitleClass} w-full overflow-y-auto p-2"
      use:useActions={use}
    >
      {@render children?.()}
    </div>

    {#if title || buttons}
      <div
        class="inhouse-page-titlebar absolute flex h-16 w-full place-items-center justify-between border-b p-2 text-dark"
      >
        <div class="flex items-center gap-2">
          {#if title}
            <div class="inhouse-page-title pe-8 outline-none" tabindex="-1" id={headerId}>{title}</div>
          {/if}
          {#if description}
            <p class="text-sm text-gray-400 dark:text-gray-600">{description}</p>
          {/if}
        </div>

        {@render buttons?.()}

        {#if enabledActions.length > 0}
          <div class="hidden md:block">
            <HStack gap={0}>
              {#each enabledActions as action, i (i)}
                <Button
                  variant="ghost"
                  size="small"
                  color={action.color ?? 'secondary'}
                  leadingIcon={action.icon}
                  onclick={(event: MouseEvent) => action.onAction({ event, action })}
                  title={action.data?.title}
                >
                  {action.title}
                </Button>
              {/each}
            </HStack>
          </div>

          <ContextMenuButton aria-label={$t('open')} items={actions} class="md:hidden" />
        {/if}
      </div>
    {/if}
  </main>
</div>

{#if !hideNavbar}
  <MobileGlassNavigation />
{/if}

<style>
  .library-layout {
    background: var(--photos-chrome);
  }
  .library-surface {
    background: var(--photos-surface);
    min-height: 0;
  }
  @media (min-width: 768px) {
    .library-surface {
      border-radius: 24px;
      overflow: clip;
      margin-inline-end: 14px;
      margin-bottom: 14px;
    }
    .inhouse-page-titlebar {
      height: 64px;
      border-bottom: 0;
      padding-inline: 24px;
    }
    .inhouse-page-title {
      font-size: 1.5rem;
      letter-spacing: -0.02em;
      font-weight: 450;
    }
    .inhouse-page-scroll {
      padding-inline: 16px;
    }
  }
  @media (min-width: 768px) and (max-width: 849px) {
    .library-surface {
      margin-inline-start: 14px;
    }
  }
</style>
