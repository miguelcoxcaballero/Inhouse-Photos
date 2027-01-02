<script lang="ts">
  import { Route } from '#lib/route.ts';
  import { t } from 'svelte-i18n';
</script>

<a href={Route.photos()}>{$t('photos')}</a>
