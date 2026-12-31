<script lang="ts">
  interface Props {
    compact?: boolean;
    class?: string;
  }
  let { compact = false, class: className = '' }: Props = $props();
</script>

<span class="inhouse-brand {className}" aria-label="Inhouse Photos">
  <img src="/inhouse-photos-mark.svg?v=9" width="38" height="38" alt="" />
  {#if !compact}
    <span><b>inhouse</b> Photos</span>
  {/if}
</span>

<style>
  .inhouse-brand {
    display: inline-flex;
    align-items: center;
    gap: 0.48rem;
    color: var(--photos-secondary);
    font-size: 1.375rem;
    font-weight: 430;
    letter-spacing: -0.023em;
    line-height: 1;
    white-space: nowrap;
  }
  b {
    font-weight: 570;
    color: var(--photos-text);
  }
  img {
    width: 2.4rem;
    height: 2.4rem;
    flex: none;
  }
  @media (max-width: 380px) {
    .inhouse-brand {
      font-size: 1.22rem;
      gap: 0.34rem;
    }
    img {
      width: 2.125rem;
      height: 2.125rem;
    }
  }
</style>
