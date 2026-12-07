<script setup>
import { ref, computed, watch } from 'vue'
import { readError } from '../api'
import { useApi } from '../composables/useApi'

const props = defineProps({ orderId: { type: Number, required: true } })
const emit = defineEmits(['close', 'open-order', 'changed'])
const { authFetch } = useApi()

const order = ref(null)
const loading = ref(false)
const error = ref('')
const retrying = ref(false)
const reconciling = ref(false)
const actionError = ref('')
const actionMessage = ref('')
let seq = 0

const labels = {
        Created: 'Order placed',
        Paid: 'Payment received',
        PaymentExpired: 'Payment window expired',
        StatusChanged: 'Status changed',
        RefundRequested: 'Refund requested',
        RefundUpdated: 'Refund update',
        RefundError: 'Refund problem',
}

const outcomes = {
        Paid: 'Stripe says this was paid. The order is now active.',
        Expired: 'The payment window had ended, so the order was cancelled and its stock returned.',
        StillOpen: 'The customer can still pay. The payment window has not ended.',
        StripeUnavailable: 'Could not get an answer from Stripe. Try again shortly.',
        NotPending: 'This order is no longer waiting for payment.',
        NotFound: 'No payment session was found for this order.',
}

const canRetry = computed(() => {
        const o = order.value
        return !!o && o.status === 'Cancelled' && !!o.paidAt &&
            (!o.refundId || ['failed', 'canceled'].includes(o.refundStatus))
})

const canReconcile = computed(() => order.value?.status === 'PendingPayment')

async function load(id) {
        const mine = ++seq
        loading.value = true
        error.value = ''

        try {
            const response = await authFetch(`/api/staff/orders/${id}`)
            if (mine !== seq) return

            if (!response.ok) {
                order.value = null
                error.value = await readError(response, 'Could not load the order.')
                return
            }

            order.value = await response.json()
        } catch (e) {
            if (mine === seq && e.message !== 'Session expired') {
                error.value = 'Could not reach the server.'
            }
            console.error(e)
        } finally {
            if (mine === seq) loading.value = false
        }
}

async function retryRefund() {
        if (retrying.value || !order.value) return
        if (!confirm(`Retry the refund for order #${order.value.id}?`)) return

        retrying.value = true
        actionError.value = ''
        actionMessage.value = ''

        try {
            const response = await authFetch(`/api/orders/${order.value.id}/refund`, { method: 'POST' })

            if (!response.ok) {
                actionError.value = await readError(response, 'Could not retry the refund.')
            } else {
                emit('changed')
            }
        } catch (e) {
            if (e.message !== 'Session expired') actionError.value = 'Could not reach the server.'
            console.error(e)
        } finally {
            retrying.value = false
            await load(props.orderId)   // an attempt adds events either way
        }
}

async function reconcile() {
        if (reconciling.value || !order.value) return

        reconciling.value = true
        actionError.value = ''
        actionMessage.value = ''

        try {
            const response = await authFetch(`/api/staff/orders/${order.value.id}/reconcile`, { method: 'POST' })

            if (!response.ok) {
                actionError.value = await readError(response, 'Could not check with Stripe.')
            } else {
                const data = await response.json()
                actionMessage.value = outcomes[data.outcome] ?? data.outcome
                emit('changed')
            }
        } catch (e) {
            if (e.message !== 'Session expired') actionError.value = 'Could not reach the server.'
            console.error(e)
        } finally {
            reconciling.value = false
            await load(props.orderId)
        }
}

watch(() => props.orderId, (id) => {
        actionError.value = ''
        actionMessage.value = ''
        load(id)
}, { immediate: true })

const fmt = (iso) => (iso ? new Date(iso).toLocaleString() : '-')
const money = (n) => `$${Number(n).toFixed(2)}`
</script>

<template>
    <aside class="panel">
        <button class="close" @click="emit('close')">Close</button>

        <p v-if="loading && !order">Loading...</p>
        <p v-else-if="error" class="error">{{ error }}</p>

        <template v-else-if="order">
            <h2>
                Order #{{ order.id }}
                <span class="chip" :class="`chip-${order.status}`">{{ order.status }}</span>
            </h2>

            <p>
                {{ order.orderType === 'DineIn' ? `Table ${order.tableLabel}` : 'Takeaway' }}
                <template v-if="order.customerName">
                    &middot; {{ order.customerName }}
                </template>
            </p>

            <div v-if="canReconcile" class="action-box">
                <p class="note">
                    Waiting for a payment confirmation. If the payment window has passed, this asks
                    Stripe what happened and settles the order.
                </p>
                <button class="primary" :disabled="reconciling" @click="reconcile">
                    {{ reconciling ? 'Checking...' : 'Check with Stripe' }}
                </button>
            </div>

            <p v-if="actionMessage" class="ok">{{ actionMessage }}</p>
            <p v-if="actionError" class="error">{{ actionError }}</p>

            <h3>Timeline</h3>
            <p v-if="order.timelineReconstructed" class="note">
                Placed before event logging existed, so these times are rebuilt from saved timestamps
                and don't show who made each change.
            </p>
            <ol class="timeline">
                <li v-for="(t, i) in order.timeline" :key="i">
                    <span class="when">{{ fmt(t.at) }}</span>
                    <strong>{{ labels[t.type] ?? t.type }}</strong>
                    <span class="actor">by {{ t.actor }}</span>
                    <span v-if="t.detail" class="detail">{{ t.detail }}</span>
                </li>
            </ol>

            <h3>Payment and refund</h3>
            <dl>
                <dt>Paid</dt>
                <dd>{{ fmt(order.paidAt) }}</dd>
                <dt>Stripe session</dt>
                <dd class="mono">{{ order.paymentRef ?? '-' }}</dd>
                <dt>Refund</dt>
                <dd>{{ order.refundStatus ?? 'none' }}</dd>
                <template v-if="order.refundId">
                    <dt>Refund ID</dt>
                    <dd class="mono">{{ order.refundId }}</dd>
                    <dt>Refunded</dt>
                    <dd>{{ fmt(order.refundedAt) }}</dd>
                    <dt>Attempts</dt>
                    <dd>{{ order.refundAttempts }}</dd>
                </template>
            </dl>

            <div v-if="canRetry" class="action-box">
                <button class="danger" :disabled="retrying" @click="retryRefund">
                    {{ retrying ? 'Retrying...' : 'Retry refund' }}
                </button>
            </div>

            <h3>Items</h3>
            <ul>
                <li v-for="line in order.items" :key="line.menuItemId">
                    {{ line.quantity }}x {{ line.name }} ({{ money(line.unitPrice) }})
                </li>
            </ul>
            <p><strong>Total: {{ money(order.total) }}</strong></p>

            <h3>Tracking</h3>
            <p class="mono">{{ order.trackingCode }}</p>
            <a :href="`/track/${order.trackingCode}`" target="_blank" rel="noopener">Open customer view</a>

            <template v-if="order.otherOrdersByName.length">
                <h3>Other orders under this name</h3>
                <ul>
                    <li v-for="o in order.otherOrdersByName" :key="o.id">
                        <button class="link" @click="emit('open-order', o.id)">#{{ o.id }}</button>
                        {{ o.status }}, {{ money(o.total) }}, {{ fmt(o.createdAt) }}
                    </li>
                </ul>
                <p class="note">Names aren't verified or unique, so these may be different people.</p>
            </template>
        </template>
    </aside>
</template>

<style scoped>
    .panel {
        background: #fff;
        border: 1px solid #ddd;
        border-radius: 8px;
        padding: 1rem 1.25rem;
        position: relative;
    }

    .close {
        position: absolute;
        top: 0.75rem;
        right: 0.75rem;
    }

    h2 {
        margin-top: 0;
    }

    h3 {
        margin: 1rem 0 0.25rem;
        font-size: 1rem;
    }

    .chip {
        margin-left: 0.5rem;
        padding: 0.1rem 0.6rem;
        border-radius: 999px;
        background: #eee;
        font-size: 0.85rem;
    }

    .chip-Cancelled {
        background: #ffebee;
        color: #b00020;
    }

    .chip-Completed {
        background: #e8f5e9;
        color: #2e7d32;
    }

    .chip-PendingPayment {
        background: #fff8e1;
        color: #8a6d00;
    }

    .timeline {
        list-style: none;
        padding: 0;
        margin: 0;
    }

        .timeline li {
            padding: 0.3rem 0;
            border-bottom: 1px solid #f0f0f0;
        }

    .when {
        display: block;
        color: #666;
        font-size: 0.8rem;
    }

    .actor {
        color: #666;
        margin-left: 0.25rem;
    }

    .detail {
        display: block;
        color: #444;
        font-size: 0.9rem;
    }

    dl {
        display: grid;
        grid-template-columns: max-content 1fr;
        gap: 0.2rem 1rem;
        margin: 0;
    }

    dt {
        color: #666;
    }

    dd {
        margin: 0;
        overflow-wrap: anywhere;
    }

    .mono {
        font-family: monospace;
        font-size: 0.85rem;
    }

    .note {
        color: #666;
        font-size: 0.85rem;
        margin: 0 0 0.5rem;
    }

    .error {
        color: #b00020;
    }

    .ok {
        color: #2e7d32;
        font-weight: 600;
    }

    .action-box {
        margin: 0.75rem 0;
    }

        .action-box button {
            min-height: 40px;
            padding: 0.4rem 1rem;
            border: none;
            border-radius: 6px;
            color: #fff;
            font-weight: 600;
            cursor: pointer;
        }

            .action-box button:disabled {
                opacity: 0.5;
                cursor: not-allowed;
            }

    .primary {
        background: #1565c0;
    }

    .danger {
        background: #b00020;
    }

    .link {
        background: none;
        border: none;
        padding: 0;
        color: #1565c0;
        cursor: pointer;
        text-decoration: underline;
        font: inherit;
    }
</style>