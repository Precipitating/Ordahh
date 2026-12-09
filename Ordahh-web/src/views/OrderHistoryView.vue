<script setup>
import { ref, reactive, computed, onMounted, watch } from 'vue'
import StaffNav from '../components/StaffNav.vue'
import StatusBadge from '../components/StatusBadge.vue'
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
    <main class="staff">
        <StaffNav />

        <header class="page-head">
            <h1>Order history</h1>
            <button :disabled="exporting || result.total === 0" @click="exportXlsx">
                {{ exporting ? 'Exporting...' : 'Export Excel' }}
            </button>
        </header>

        <section class="card filters">
            <input v-model="filters.search" class="search"
                   placeholder="Search order #, tracking code or link, name, table, cs_..., re_..." />

            <div class="toolbar">
                <label class="field">
                    Status
                    <select v-model="filters.status">
                        <option value="">Any</option>
                        <option>Received</option>
                        <option>Preparing</option>
                        <option>Completed</option>
                        <option>Cancelled</option>
                        <option>PendingPayment</option>
                    </select>
                </label>

                <label class="field">
                    Payment
                    <select v-model="filters.paid">
                        <option value="">Any</option>
                        <option value="true">Paid</option>
                        <option value="false">Unpaid</option>
                    </select>
                </label>

                <label class="field">
                    Refund
                    <select v-model="filters.refund">
                        <option value="">Any</option>
                        <option value="none">No refund</option>
                        <option value="succeeded">Refunded</option>
                        <option value="needs-action">Needs refund</option>
                    </select>
                </label>

                <label class="field">From <input type="date" v-model="filters.from" /></label>
                <label class="field">To <input type="date" v-model="filters.to" /></label>
                <button class="btn-ghost" @click="clearFilters">Clear filters</button>
            </div>
        </section>

        <p v-if="exportError" class="alert alert-error">{{ exportError }}</p>
        <p v-if="result.total > exportLimit" class="alert alert-info">
            The export includes the newest {{ exportLimit }} of these {{ result.total }} orders. Narrow the dates to get the rest.
        </p>

        <div class="layout" :class="{ split: selectedId !== null }">
            <section>
                <p v-if="error" class="alert alert-error">{{ error }}</p>
                <p v-else-if="loading && result.items.length === 0" class="loading">Loading...</p>
                <p v-else-if="result.items.length === 0" class="card empty">No orders match these filters.</p>

                <div v-if="result.items.length" class="table-wrap">
                    <table class="clickable">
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
                                <td><strong>#{{ o.id }}</strong></td>
                                <td>{{ fmt(o.createdAt) }}</td>
                                <td>
                                    {{ o.orderType === 'DineIn' ? `Table ${o.tableLabel}` : 'Takeaway' }}
                                    <span v-if="o.customerName" class="muted block">{{ o.customerName }}</span>
                                </td>
                                <td><StatusBadge :status="o.status" /></td>
                                <td>
                                    <span v-if="o.paidAt" class="badge badge-success">Paid</span>
                                    <span v-else class="muted">-</span>
                                </td>
                                <td>
                                    <span v-if="o.needsRefund" class="badge badge-danger">Needs refund</span>
                                    <span v-else-if="o.refundStatus" class="badge"
                                          :class="o.refundStatus === 'succeeded' ? 'badge-success' : 'badge-warning'">
                                        {{ o.refundStatus }}
                                    </span>
                                    <span v-else class="muted">-</span>
                                </td>
                                <td class="num">{{ money(o.total) }}</td>
                            </tr>
                        </tbody>
                    </table>
                </div>

                <div class="pager">
                    <button :disabled="page <= 1" @click="goTo(page - 1)">Previous</button>
                    <span class="muted">Page {{ page }} of {{ totalPages }} ({{ result.total }} orders)</span>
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
    .filters {
        display: grid;
        gap: var(--space-3);
        margin-bottom: var(--space-4);
    }

    .search {
        width: 100%;
    }

    .block {
        display: block;
    }

    .pager {
        display: flex;
        align-items: center;
        justify-content: center;
        gap: var(--space-4);
        margin-top: var(--space-4);
    }
</style>