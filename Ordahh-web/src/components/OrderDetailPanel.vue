<script setup>
import { ref, computed, watch } from 'vue'
import StatusBadge from './StatusBadge.vue'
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
const discountTotal = computed(() =>
    (order.value?.items ?? []).reduce(
        (sum, l) => l.originalUnitPrice != null ? sum + (l.originalUnitPrice - l.unitPrice) * l.quantity : sum, 0)
)
</script>

<template>
    <aside class="panel card">
        <button class="close btn-ghost btn-sm" @click="emit('close')" aria-label="Close">Close</button>

        <p v-if="loading && !order" class="loading">Loading...</p>
        <p v-else-if="error" class="alert alert-error">{{ error }}</p>

        <template v-else-if="order">
            <header class="head">
                <h2>Order #{{ order.id }}</h2>
                <StatusBadge :status="order.status" />
            </header>

            <p class="who">
                <strong>{{ order.orderType === 'DineIn' ? `Table ${order.tableLabel}` : 'Takeaway' }}</strong>
                <template v-if="order.customerName">
                    <span class="dot">&middot;</span>
                    {{ order.customerName }}
                </template>
            </p>

            <div v-if="canReconcile" class="alert alert-warning">
                <p>
                    Waiting for a payment confirmation. If the payment window has passed, this asks
                    Stripe what happened and settles the order.
                </p>
                <button class="btn-primary btn-sm" :disabled="reconciling" @click="reconcile">
                    {{ reconciling ? 'Checking...' : 'Check with Stripe' }}
                </button>
            </div>

            <p v-if="actionMessage" class="alert alert-success">{{ actionMessage }}</p>
            <p v-if="actionError" class="alert alert-error">{{ actionError }}</p>

            <h3>Timeline</h3>
            <p v-if="order.timelineReconstructed" class="muted">
                Placed before event logging existed, so these times are rebuilt from saved timestamps
                and don't show who made each change.
            </p>
            <ol class="timeline">
                <li v-for="(t, i) in order.timeline" :key="i" :class="{ problem: t.type === 'RefundError' }">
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

            <div v-if="canRetry" class="retry">
                <button class="btn-danger" :disabled="retrying" @click="retryRefund">
                    {{ retrying ? 'Retrying...' : 'Retry refund' }}
                </button>
            </div>

            <h3>Items</h3>
            <ul class="items">
                <li v-for="line in order.items" :key="line.menuItemId">
                    <span>
                        {{ line.quantity }}&times; {{ line.name }}
                        <small v-if="line.discountName" class="disc-tag">{{ line.discountName }}</small>
                    </span>
                    <span class="muted">
                        <s v-if="line.originalUnitPrice != null" class="was">{{ money(line.originalUnitPrice * line.quantity) }}</s>
                        {{ money(line.unitPrice * line.quantity) }}
                    </span>
                </li>
            </ul>
            <p v-if="discountTotal > 0" class="saved"><span>Discounts</span><span>-{{ money(discountTotal) }}</span></p>
            <p class="total"><span>Total</span><strong>{{ money(order.total) }}</strong></p>

            <h3>Tracking</h3>
            <p class="mono">{{ order.trackingCode }}</p>
            <a :href="`/track/${order.trackingCode}`" target="_blank" rel="noopener">Open customer view</a>

            <template v-if="order.otherOrdersByName.length">
                <h3>Other orders under this name</h3>
                <ul class="others">
                    <li v-for="o in order.otherOrdersByName" :key="o.id">
                        <button class="btn-link" @click="emit('open-order', o.id)">#{{ o.id }}</button>
                        <StatusBadge :status="o.status" />
                        <span class="muted">{{ money(o.total) }}, {{ fmt(o.createdAt) }}</span>
                    </li>
                </ul>
                <p class="muted">Names aren't verified or unique, so these may be different people.</p>
            </template>
        </template>
    </aside>
</template>

<style scoped>
    .panel {
        position: sticky;
        top: var(--space-4);
        max-height: calc(100vh - 2rem);
        overflow-y: auto;
        padding: var(--space-4) var(--space-5);
    }

    @media (max-width: 960px) {
        .panel {
            position: static;
            max-height: none;
        }
    }

    .close {
        position: absolute;
        top: var(--space-3);
        right: var(--space-3);
    }

    .head {
        display: flex;
        align-items: center;
        gap: var(--space-3);
        padding-right: 4rem;
    }

        .head h2 {
            margin: 0;
        }

    .who {
        margin: var(--space-2) 0 var(--space-4);
    }

    .dot {
        margin: 0 0.4rem;
        color: var(--text-muted);
    }

    h3 {
        margin: var(--space-5) 0 var(--space-2);
        font-size: 0.8rem;
        letter-spacing: 0.05em;
        text-transform: uppercase;
        color: var(--text-muted);
    }

    .alert p {
        margin: 0 0 var(--space-2);
    }

    .timeline {
        list-style: none;
        margin: 0 0 0 0.4rem;
        padding: 0 0 0 1rem;
        border-left: 2px solid var(--border);
    }

        .timeline li {
            position: relative;
            padding: 0 0 var(--space-3);
        }

            .timeline li::before {
                content: "";
                position: absolute;
                top: 0.35rem;
                left: calc(-1rem - 0.35rem - 1px);
                width: 0.7rem;
                height: 0.7rem;
                border: 2px solid var(--surface);
                border-radius: 50%;
                background: var(--accent);
            }

            .timeline li.problem::before {
                background: var(--danger);
            }

    .when {
        display: block;
        color: var(--text-muted);
        font-size: 0.8rem;
    }

    .actor {
        margin-left: 0.3rem;
        color: var(--text-muted);
        font-size: 0.9rem;
    }

    .detail {
        display: block;
        color: var(--text);
        font-size: 0.9rem;
    }

    dl {
        display: grid;
        grid-template-columns: max-content 1fr;
        gap: 0.25rem 1rem;
        margin: 0;
    }

    dt {
        color: var(--text-muted);
    }

    dd {
        margin: 0;
        overflow-wrap: anywhere;
    }

    .retry {
        margin-top: var(--space-3);
    }

    .items, .others {
        list-style: none;
        margin: 0;
        padding: 0;
    }

        .items li {
            display: flex;
            justify-content: space-between;
            gap: var(--space-3);
            padding: 0.3rem 0;
            border-bottom: 1px dashed var(--border);
        }

    .total {
        display: flex;
        justify-content: space-between;
        margin: var(--space-2) 0 0;
        font-size: 1.05rem;
    }

    .others li {
        display: flex;
        flex-wrap: wrap;
        align-items: center;
        gap: var(--space-2);
        padding: 0.25rem 0;
    }

    .was {
        margin-right: 0.35rem;
        color: var(--text-muted);
    }

    .disc-tag {
        margin-left: 0.35rem;
        padding: 0.1rem 0.45rem;
        border-radius: 999px;
        background: var(--success-soft);
        color: var(--success-text);
        font-size: 0.75rem;
    }

    .saved {
        display: flex;
        justify-content: space-between;
        margin: 0.25rem 0;
        color: var(--success-text);
    }
</style>