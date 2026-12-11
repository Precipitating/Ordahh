<script setup>
import { computed } from 'vue'
import { useNow, formatEnds } from '../composables/useDeals'

const props = defineProps({
        item: { type: Object, required: true }
})

const emit = defineEmits(['add'])

const now = useNow()
const onSale = computed(() => props.item.originalPrice != null)
const ends = computed(() => formatEnds(props.item.discountEndsAt, now.value))
const money = (n) => `$${Number(n).toFixed(2)}`
</script>

<template>
    <div class="item" :class="{ 'on-sale': onSale, 'sold-out': !item.isAvailable }">
        <span v-if="onSale" class="deal-badge">
            {{ item.discountName }} &middot; {{ item.discountLabel }}
        </span>

        <div class="row">
            <div class="info">
                <strong>{{ item.name }}</strong>
                <p v-if="item.description">{{ item.description }}</p>
                <p v-if="onSale && ends" class="ends" aria-live="off">{{ ends }}</p>
            </div>

            <div class="price-col">
                <span v-if="onSale" class="price was">
                    <span class="sr-only">Was </span>{{ money(item.originalPrice) }}
                </span>
                <span class="price" :class="{ now: onSale }">
                    <span v-if="onSale" class="sr-only">Now </span>{{ money(item.price) }}
                </span>
            </div>

            <button :disabled="!item.isAvailable" @click="emit('add', item)">
                {{ item.isAvailable ? 'Add' : 'Sold out' }}
            </button>
        </div>
    </div>
</template>

<style scoped>
    .item {
        display: grid;
        gap: 0.6rem;
        box-sizing: border-box;
        height: 100%;
        padding: 1rem 1.1rem;
        background: var(--m-surface, #fff);
        border: 1px solid var(--m-border, #e7e2da);
        border-radius: 18px;
    }

        .item.on-sale {
            border-color: var(--m-success, #15803d);
        }

    .deal-badge {
        justify-self: start;
        padding: 0.15rem 0.65rem;
        border-radius: 999px;
        background: var(--m-success-soft, #dcfce7);
        color: var(--m-success, #15803d);
        font-size: 0.78rem;
        font-weight: 700;
    }

    .row {
        display: flex;
        align-items: center;
        gap: 0.75rem;
    }

    .info {
        flex: 1;
        min-width: 0;
    }

        .info p {
            margin: 0.25rem 0 0;
            color: var(--m-muted, #666);
            font-size: 0.9rem;
        }

        .info .ends {
            color: var(--m-success, #15803d);
            font-weight: 600;
        }

    .price-col {
        display: grid;
        justify-items: end;
        font-variant-numeric: tabular-nums;
    }

    .price {
        font-weight: 700;
    }

        .price.was {
            color: var(--m-muted, #888);
            font-size: 0.85rem;
            font-weight: 500;
            text-decoration: line-through;
        }

        .price.now {
            color: var(--m-success, #15803d);
        }

    .sold-out .price {
        opacity: 0.6;
    }

    button {
        padding: 0.5rem 1rem;
        border: none;
        border-radius: 999px;
        background: var(--m-accent, #c2410c);
        color: var(--on-accent, #fff);
        font: inherit;
        font-weight: 600;
        cursor: pointer;
    }

        button:hover:not(:disabled) {
            background: var(--m-accent-hover, #9a3412);
        }

        button:disabled {
            opacity: 0.5;
            cursor: not-allowed;
        }

    .sr-only {
        position: absolute;
        width: 1px;
        height: 1px;
        overflow: hidden;
        clip: rect(0, 0, 0, 0);
        white-space: nowrap;
    }
</style>