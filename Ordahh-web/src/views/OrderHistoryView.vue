<script setup>
import { ref, reactive, computed, onMounted, watch } from 'vue'
import StaffNav from '../components/StaffNav.vue'
import OrderDetailPanel from '../components/OrderDetailPanel.vue'
import { readError } from '../api'
import { useApi } from '../composables/useApi'

const { authFetch } = useApi()

const filters = reactive({ search: '', status: '', from: '', to: '', paid: '', refund: '' })
const page = ref(1)
const pageSize = 25
const exportLimit = 10000
const result = ref({ items: [], total: 0 })
const loading = ref(true)
const error = ref('')
const selectedId = ref(null)
const exporting = ref(false)
const exportError = ref('')
let seq = 0
let timer

const totalPages = computed(() => Math.max(1, Math.ceil(result.value.total / pageSize)))

const money = (n) => `$${Number(n).toFixed(2)}`
const fmt = (iso) => (iso ? new Date(iso).toLocaleString() : '-')

function filterParams() {
        const params = new URLSearchParams()
        for (const [key, value] of Object.entries(filters)) {
            if (value !== '') params.set(key, value)
        }
        return params
}

async function load() {
        const mine = ++seq
        loading.value = true
        error.value = ''

        const params = filterParams()
        params.set('page', page.value)
        params.set('pageSize', pageSize)

        try {
            const response = await authFetch(`/api/staff/orders?${params}`)
            if (mine !== seq) return

            if (!response.ok) {
                error.value = await readError(response, 'Could not load orders.')
                return
            }

            result.value = await response.json()
        } catch (e) {
            if (mine === seq && e.message !== 'Session expired') {
                error.value = 'Could not reach the server.'
            }
            console.error(e)
        } finally {
            if (mine === seq) loading.value = false
        }
}

// downloads the current filters as an Excel file (the request needs the login header, so a plain link won't do)
async function exportXlsx() {
        if (exporting.value) return

        exporting.value = true
        exportError.value = ''

        try {
            const response = await authFetch(`/api/staff/orders/export?${filterParams()}`)

            if (!response.ok) {
                exportError.value = await readError(response, 'Could not export the orders.')
                return
            }

            const blob = await response.blob()
            const url = URL.createObjectURL(blob)
            const link = document.createElement('a')
            link.href = url
            link.download = `orders-${new Date().toLocaleDateString('en-CA')}.xlsx`
            document.body.appendChild(link)
            link.click()
            link.remove()
            URL.revokeObjectURL(url)
        } catch (e) {
            if (e.message !== 'Session expired') exportError.value = 'Could not reach the server.'
            console.error(e)
        } finally {
            exporting.value = false
        }
}

function goTo(p) {
        page.value = Math.min(Math.max(1, p), totalPages.value)
        load()
}

// any filter change goes back to page 1; the delay keeps typing from firing a request per key
watch(filters, () => {
        clearTimeout(timer)
        timer = setTimeout(() => {
            page.value = 1
            load()
        }, 300)
})

function clearFilters() {
        Object.keys(filters).forEach(k => (filters[k] = ''))
}

onMounted(load)
</script>

<template>
    <main>
        <StaffNav />
        <h1>Order history</h1>

        <div class="filters">
            <input v-model="filters.search" class="search"
                   placeholder="Order #, tracking code or link, name, table, cs_..., re_..." />

            <select v-model="filters.status">
                <option value="">Any status</option>
                <option>Received</option>
                <option>Preparing</option>
                <option>Completed</option>
                <option>Cancelled</option>
                <option>PendingPayment</option>
            </select>

            <select v-model="filters.paid">
                <option value="">Paid or unpaid</option>
                <option value="true">Paid</option>
                <option value="false">Unpaid</option>
            </select>

            <select v-model="filters.refund">
                <option value="">Any refund state</option>
                <option value="none">No refund</option>
                <option value="succeeded">Refunded</option>
                <option value="needs-action">Needs refund</option>
            </select>

            <label>From <input type="date" v-model="filters.from" /></label>
            <label>To <input type="date" v-model="filters.to" /></label>
            <button @click="clearFilters">Clear</button>
            <button :disabled="exporting || result.total === 0" @click="exportXlsx">
                {{ exporting ? 'Exporting...' : 'Export Excel' }}
            </button>
        </div>

        <p v-if="exportError" class="error">{{ exportError }}</p>
        <p v-if="result.total > exportLimit" class="note">
            The export includes the newest {{ exportLimit }} of these {{ result.total }} orders. Narrow the dates to get the rest.
        </p>

        <div class="layout" :class="{ split: selectedId !== null }">
            <section>
                <p v-if="error" class="error">{{ error }}</p>
                <p v-else-if="loading && result.items.length === 0">Loading...</p>
                <p v-else-if="result.items.length === 0">No orders match.</p>

                <table v-if="result.items.length">
                    <thead>
                        <tr>
                            <th>Order</th>
                            <th>Placed</th>
                            <th>Who</th>
                            <th>Status</th>
                            <th>Paid</th>
                            <th>Refund</th>
                            <th class="num">Total</th>
                        </tr>
                    </thead>
                    <tbody>
                        <tr v-for="o in result.items" :key="o.id"
                            :class="{ selected: o.id === selectedId }"
                            @click="selectedId = o.id">
                            <td>#{{ o.id }}</td>
                            <td>{{ fmt(o.createdAt) }}</td>
                            <td>
                                {{ o.orderType === 'DineIn' ? `Table ${o.tableLabel}` : 'Takeaway' }}
                                <span v-if="o.customerName" class="muted">{{ o.customerName }}</span>
                            </td>
                            <td>{{ o.status }}</td>
                            <td>{{ o.paidAt ? 'Yes' : 'No' }}</td>
                            <td>
                                <span v-if="o.needsRefund" class="bad">Needs refund</span>
                                <span v-else>{{ o.refundStatus ?? '-' }}</span>
                            </td>
                            <td class="num">{{ money(o.total) }}</td>
                        </tr>
                    </tbody>
                </table>

                <div class="pager">
                    <button :disabled="page <= 1" @click="goTo(page - 1)">Previous</button>
                    <span>Page {{ page }} of {{ totalPages }} ({{ result.total }} orders)</span>
                    <button :disabled="page >= totalPages" @click="goTo(page + 1)">Next</button>
                </div>
            </section>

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

    .filters {
        display: flex;
        flex-wrap: wrap;
        gap: 0.5rem;
        align-items: center;
        margin-bottom: 1rem;
    }

    .search {
        flex: 1 1 320px;
        padding: 0.4rem 0.6rem;
    }

    .layout {
        display: grid;
        gap: 1rem;
        grid-template-columns: 1fr;
        align-items: start;
    }

        .layout.split {
            grid-template-columns: minmax(0, 1.4fr) minmax(320px, 1fr);
        }

    @media (max-width: 900px) {
        .layout.split {
            grid-template-columns: 1fr;
        }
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

    .muted {
        display: block;
        color: #666;
        font-size: 0.85rem;
    }

    .note {
        color: #666;
        font-size: 0.9rem;
    }

    .bad {
        color: #b00020;
        font-weight: 700;
    }

    .error {
        color: #b00020;
    }

    .pager {
        display: flex;
        gap: 1rem;
        align-items: center;
        margin-top: 0.75rem;
    }
</style>