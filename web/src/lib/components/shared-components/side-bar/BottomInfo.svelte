<script lang="ts">
  import { websocketStore } from '#lib/stores/websocket.ts';
  import ServerStatus from './ServerStatus.svelte';
  import StorageSpace from './StorageSpace.svelte';

  let { showDetails = true }: { showDetails?: boolean } = $props();
  const { connected } = websocketStore;
</script>

<div class="mt-auto mb-6">
  <StorageSpace />
  {#if showDetails || !$connected}
    <div class="mt-3">
      <ServerStatus />
    </div>
  {/if}
</div>
