<script setup>
import { computed } from 'vue'

const props = defineProps({ status: { type: String, required: true } })

const map = {
        PendingPayment: { label: 'Awaiting payment', tone: 'accent' },
        Received: { label: 'New', tone: 'warning' },
        Preparing: { label: 'Preparing', tone: 'info' },
        Completed: { label: 'Completed', tone: 'success' },
        Cancelled: { label: 'Cancelled', tone: 'danger' },
}

const view = computed(() => map[props.status] ?? { label: props.status, tone: 'neutral' })
</script>

<template>
    <span class="badge" :class="`badge-${view.tone}`">{{ view.label }}</span>
</template>