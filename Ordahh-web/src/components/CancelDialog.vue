<script setup>
import { computed } from 'vue'
import { useTheme } from '../composables/useTheme'

const { preference, cycle } = useTheme()

const label = computed(() =>
        ({ system: 'Auto', dark: 'Dark', light: 'Light' })[preference.value]
)
</script>

<template>
    <button class="theme-toggle" type="button"
            :aria-label="`Colour theme: ${label}. Press to change.`"
            @click="cycle">
        <svg v-if="preference === 'dark'" viewBox="0 0 24 24" fill="none" stroke="currentColor"
             stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
            <path d="M21 12.8A9 9 0 1 1 11.2 3a7 7 0 0 0 9.8 9.8z" />
        </svg>
        <svg v-else-if="preference === 'light'" viewBox="0 0 24 24" fill="none" stroke="currentColor"
             stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
            <circle cx="12" cy="12" r="4" />
            <path d="M12 2v2M12 20v2M4.9 4.9l1.4 1.4M17.7 17.7l1.4 1.4M2 12h2M20 12h2M4.9 19.1l1.4-1.4M17.7 6.3l1.4-1.4" />
        </svg>
        <svg v-else viewBox="0 0 24 24" fill="none" stroke="currentColor"
             stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
            <circle cx="12" cy="12" r="9" />
            <path d="M12 3v18" />
            <path d="M12 3a9 9 0 0 1 0 18z" fill="currentColor" stroke="none" />
        </svg>
        <span>{{ label }}</span>
    </button>
</template>

<style scoped>
    .theme-toggle {
        position: fixed;
        left: 1rem;
        bottom: 1rem;
        z-index: 40;
        display: inline-flex;
        align-items: center;
        gap: 0.4rem;
        min-height: 36px;
        padding: 0.35rem 0.8rem;
        border: 1px solid var(--border-strong);
        border-radius: 999px;
        background: var(--surface);
        color: var(--text);
        box-shadow: var(--shadow-sm);
        font: inherit;
        font-size: 0.85rem;
        font-weight: 600;
        cursor: pointer;
    }

        .theme-toggle:hover {
            background: var(--surface-2);
        }

        .theme-toggle svg {
            width: 16px;
            height: 16px;
        }
</style>