<script setup>
import { ref, onMounted } from 'vue'
import StaffNav from '../components/StaffNav.vue'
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
        },
        {
            key: 'refundsInFlight',
            title: 'Refunds still processing',
            help: 'Stripe accepted these but has not finished them. They normally settle on their own.',
        },
        {
            key: 'stalePayments',
            title: 'Payment window passed with no confirmation',
            help: 'No payment or expiry event arrived. Check the payment in Stripe, and that webhooks are reaching the server, before acting. These orders are still holding their stock.',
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
    <main>
        <StaffNav />
        <h1>Needs attention</h1>
        <button @click="load" :disabled="loading">Refresh</button>

        <p v-if="error" class="error">{{ error }}</p>
        <p v-else-if="loading && isEmpty()">Loading...</p>
        <p v-else-if="isEmpty()" class="ok">Nothing needs attention.</p>

        <div class="layout" :class="{ split: selectedId !== null }">
            <div>
                <section v-for="s in sections" :key="s.key" v-show="data[s.key].length">
                    <h2>{{ s.title }} <span class="count">{{ data[s.key].length }}</span></h2>
                    <p class="note">{{ s.help }}</p>

                    <table>
                        <thead>
                            <tr><th>Order</th><th>Placed</th><th>Who</th><th>Status</th><th>Refund</th><th class="num">Total</th></tr>
                        </thead>
                        <tbody>
                            <tr v-for="o in data[s.key]" :key="o.id"
                                :class="{ selected: o.id === selectedId }"
                                @click="selectedId = o.id">
                                <td>#{{ o.id }}</td>
                                <td>{{ fmt(o.createdAt) }}</td>
                                <td>{{ o.orderType === 'DineIn' ? `Table ${o.tableLabel}` : 'Takeaway' }}</td>
                                <td>{{ o.status }}</td>
                                <td>{{ o.refundStatus ?? '-' }}</td>
                                <td class="num">{{ money(o.total) }}</td>
                            </tr>
                        </tbody>
                    </table>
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
    main {
        max-width: 1400px;
        margin: 0 auto;
        padding: 1rem;
    }

    h2 {
        font-size: 1.1rem;
        margin-bottom: 0.25rem;
    }

    .count {
        margin-left: 0.4rem;
        padding: 0 0.5rem;
        border-radius: 999px;
        background: #ffebee;
        color: #b00020;
        font-size: 0.85rem;
    }

    .note {
        color: #666;
        font-size: 0.9rem;
        margin: 0 0 0.5rem;
    }

    .ok {
        color: #2e7d32;
        font-weight: 600;
    }

    .error {
        color: #b00020;
    }

    .layout {
        display: grid;
        gap: 1rem;
        grid-template-columns: 1fr;
        align-items: start;
        margin-top: 1rem;
    }

        .layout.split {
            grid-template-columns: minmax(0, 1.4fr) minmax(320px, 1fr);
        }

    @media (max-width: 900px) {
        .layout.split {
            grid-template-columns: 1fr;
        }
    }

    section {
        margin-bottom: 1.5rem;
    }

    table {
        width: 100%;
        border-collapse: collapse;
    }

    th, td {
        text-align: left;
        padding: 0.45rem 0.5rem;
        border-bottom: 1px solid #eee;
    }

    tbody tr {
        cursor: pointer;
    }

        tbody tr:hover, tr.selected {
            background: #f0f6ff;
        }

    .num {
        text-align: right;
    }
</style>