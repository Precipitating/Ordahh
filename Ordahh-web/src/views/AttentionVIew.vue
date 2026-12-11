<script setup>
import { ref, onMounted } from 'vue'
import StaffNav from '../components/StaffNav.vue'
import StatusBadge from '../components/StatusBadge.vue'
import OrderDetailPanel from '../components/OrderDetailPanel.vue'
import { readError } from '../api'
import { useApi } from '../composables/useApi'

const { authFetch } = useApi()

const data = ref({ needsRefund: [], refundsInFlight: [], stalePayments: [] })
const loading = ref(true)
const error = ref('')
const selectedId = ref(null)

const money = (n) => `$${Number(n).toFixed(2)}`
const fmt = (iso) => (iso ? new Date(iso).toLocaleString() : '-')

const sections = [
        {
            key: 'needsRefund',
            title: 'Cancelled and paid, but not refunded',
            help: 'The customer paid and the order was cancelled, but no refund has succeeded. Open the order and retry the refund.',
            tone: 'badge-danger',
        },
        {
            key: 'refundsInFlight',
            title: 'Refunds still processing',
            help: 'Stripe accepted these but has not finished them. They normally settle on their own.',
            tone: 'badge-warning',
        },
        {
            key: 'stalePayments',
            title: 'Payment window passed with no confirmation',
            help: 'No payment or expiry event arrived. Check the payment in Stripe, and that webhooks are reaching the server, before acting. If any item on the order tracks stock, that stock is still held.',
            tone: 'badge-warning',
        },
]

async function load() {
        loading.value = true
        error.value = ''

        try {
            const response = await authFetch('/api/staff/attention')

            if (!response.ok) {
                error.value = await readError(response, 'Could not load this page.')
                return
            }

            data.value = await response.json()
        } catch (e) {
            if (e.message !== 'Session expired') error.value = 'Could not reach the server.'
            console.error(e)
        } finally {
            loading.value = false
        }
}

const isEmpty = () => sections.every(s => data.value[s.key].length === 0)

onMounted(load)
</script>

<template>
    <main class="staff">
        <StaffNav />

        <header class="page-head">
            <h1>Needs attention</h1>
            <button :disabled="loading" @click="load">{{ loading ? 'Refreshing...' : 'Refresh' }}</button>
        </header>

        <p v-if="error" class="alert alert-error">{{ error }}</p>
        <p v-else-if="loading && isEmpty()" class="loading">Loading...</p>
        <p v-else-if="isEmpty()" class="card all-clear">
            <strong>All clear.</strong> Nothing needs attention right now.
        </p>

        <div class="layout" :class="{ split: selectedId !== null }">
            <div class="groups">
                <section v-for="s in sections" :key="s.key" v-show="data[s.key].length" class="group">
                    <h2>
                        {{ s.title }}
                        <span class="badge" :class="s.tone">{{ data[s.key].length }}</span>
                    </h2>
                    <p class="muted">{{ s.help }}</p>

                    <div class="table-wrap">
                        <table class="clickable">
                            <thead>
                                <tr><th>Order</th><th>Placed</th><th>Who</th><th>Status</th><th>Refund</th><th class="num">Total</th></tr>
                            </thead>
                            <tbody>
                                <tr v-for="o in data[s.key]" :key="o.id"
                                    :class="{ selected: o.id === selectedId }"
                                    @click="selectedId = o.id">
                                    <td><strong>#{{ o.id }}</strong></td>
                                    <td>{{ fmt(o.createdAt) }}</td>
                                    <td>{{ o.orderType === 'DineIn' ? `Table ${o.tableLabel}` : 'Takeaway' }}</td>
                                    <td><StatusBadge :status="o.status" /></td>
                                    <td>{{ o.refundStatus ?? '-' }}</td>
                                    <td class="num">{{ money(o.total) }}</td>
                                </tr>
                            </tbody>
                        </table>
                    </div>
                </section>
            </div>

            <OrderDetailPanel v-if="selectedId !== null"
                              :order-id="selectedId"
                              @close="selectedId = null"
                              @open-order="id => (selectedId = id)"
                              @changed="load" />
        </div>
    </main>
</template>

<style scoped>
    .all-clear {
        padding: var(--space-6);
        text-align: center;
        background: var(--success-soft);
        border-color: var(--success-border);
        color: var(--success-text);
    }

    .group {
        margin-bottom: var(--space-5);
    }

        .group h2 {
            display: flex;
            align-items: center;
            gap: var(--space-2);
            margin-bottom: var(--space-1);
        }
</style>