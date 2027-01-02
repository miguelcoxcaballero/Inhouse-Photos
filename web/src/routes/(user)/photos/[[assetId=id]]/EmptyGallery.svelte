<script lang="ts">
  import { Icon } from '@immich/ui';
  import { mdiPlus } from '@mdi/js';
  import { t } from 'svelte-i18n';

  let { onAdd }: { onAdd: () => void } = $props();
</script>

<section class="first-photo">
  <svg viewBox="0 0 216 142" width="198" height="130" aria-hidden="true">
    <defs>
      <clipPath id="inhouse-photo-a"><rect width="120" height="88" rx="12" /></clipPath>
      <clipPath id="inhouse-photo-b"><rect width="116" height="90" rx="12" /></clipPath>
    </defs>
    <g transform="translate(86 13) rotate(10)" clip-path="url(#inhouse-photo-a)">
      <path fill="#ffdfad" d="M0 0h120v88H0z" />
      <circle cx="88" cy="26" r="12" fill="#ff9640" />
      <path fill="#ffb45a" d="M0 52Q37 17 83 45T130 58V96H0z" />
      <path fill="#ec7a45" d="M0 50 Q41 81 99 48T130 70V96H0z" />
      <path fill="#c34d38" d="M50 88Q90 64 120 66V88z" />
    </g>
    <g transform="translate(19 44) rotate(-9)">
      <rect class="edge" x="-5" y="-5" rx="16" width="126" height="100" />
      <g clip-path="url(#inhouse-photo-b)">
        <path fill="#d6e8ff" d="M0 0H116V90H0z" />
        <circle cx="29" cy="24" r="12" fill="#ffb83e" />
        <path fill="#8cb8f5" d="M0 65Q16 31 42 45T89 58L116 90H0Z" />
        <path fill="#4285df" d="M0 82C44 79 61 29 84 29Q96 27 116 49V90H0Z" />
        <path fill="#225eb4" d="M31 90Q79 55 116 53V90Z" />
      </g>
    </g>
  </svg>
  <h1>{$t('inhouse_empty_gallery')}</h1>
  <button type="button" onclick={onAdd}>
    <Icon icon={mdiPlus} size="21" aria-hidden />
    {$t('inhouse_add_photos')}
  </button>
</section>

<style>
  .first-photo {
    min-height: min(72dvh, 680px);
    padding: 32px 12px;
    display: flex;
    flex-direction: column;
    align-items: center;
    justify-content: center;
    text-align: center;
    color: var(--photos-text);
  }
  .edge {
    fill: var(--photos-surface);
  }
  .first-photo > svg {
    max-width: min(54vw, 198px);
    height: auto;
  }
  h1 {
    margin-top: 26px;
    font-size: clamp(1.38rem, 2vw, 1.8rem);
    font-weight: 420;
    line-height: 1.25;
    letter-spacing: -0.023em;
    text-wrap: balance;
  }
  button {
    margin-top: 24px;
    display: flex;
    align-items: center;
    gap: 8px;
    min-height: 46px;
    padding: 0 24px 0 19px;
    border-radius: 40px;
    background: var(--photos-blue);
    color: var(--photos-on-blue);
    font-weight: 540;
    font-size: 1rem;
  }
  button:hover {
    background: var(--photos-blue-hover);
  }
  button:focus-visible {
    outline: 2px solid var(--photos-blue);
    outline-offset: 3px;
  }
  @media (max-height: 440px) {
    .first-photo {
      padding-block: 10px;
    }
    .first-photo > svg {
      max-width: 104px;
    }
    h1,
    button {
      margin-top: 12px;
    }
  }
</style>
