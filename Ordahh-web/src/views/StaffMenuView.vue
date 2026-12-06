<script setup>
import { ref, reactive, computed, onMounted, onUnmounted } from 'vue'
import * as signalR from '@microsoft/signalr'
import { useApi } from '../composables/useApi'
import { readError, API_URL } from '../api'
import StaffNav from '../components/StaffNav.vue'

const { authFetch } = useApi()

const items = ref([])
const loading = ref(true)
const error = ref('')
const actionError = ref('')
const busyId = ref(null)
const showArchived = ref(false)

// per-row "set stock" inputs, keyed by item id
const stockDraft = reactive({})

// categories
const categories = ref([])
const newCategory = ref('')
const categoryError = ref('')
const categoryBusy = ref(false)
const renamingId = ref(null)
const renameText = ref('')

// item form: editingId === null means "adding"
const formOpen = ref(false)
const editingId = ref(null)
const form = ref(emptyForm())
const formError = ref('')
const saving = ref(false)

// live updates
const menuConnection = new signalR.HubConnectionBuilder()
        .withUrl(`${API_URL}/hubs/menu`)
        .withAutomaticReconnect()
        .build()

/** @type {ReturnType<typeof setTimeout> | undefined} */
let refreshTimer

function emptyForm() {
        return { name: '', description: '', price: null, categoryId: null, stock: '' }
}



// hide archived rows unless asked; keep them grouped by category, then name
const visibleItems = computed(() => {
        const list = showArchived.value
            ? items.value
            : items.value.filter(i => !i.isArchived)

        return [...list].sort((a, b) =>
            a.categoryName.localeCompare(b.categoryName) || a.name.localeCompare(b.name)
        )
})

const visibleCategories = computed(() =>
        categories.value.filter(c => showArchived.value || !c.isArchived)
)

// the item form offers active categories, plus the item's current one so editing still works
const selectableCategories = computed(() =>
        categories.value.filter(c => !c.isArchived || c.id === form.value.categoryId)
)

async function load() {
        try {
            const response = await authFetch('/api/admin/menu')
            if (!response.ok) throw new Error(`Server returned ${response.status}`)
            items.value = await response.json()
            error.value = ''
        } catch (e) {
            if (e.message !== 'Session expired') error.value = 'Could not load the menu.'
            console.error(e)
        } finally {
            loading.value = false
        }
}

async function loadCategories() {
        try {
            const response = await authFetch('/api/admin/categories')
            if (!response.ok) throw new Error(`Server returned ${response.status}`)
            categories.value = await response.json()
        } catch (e) {
            if (e.message !== 'Session expired') categoryError.value = 'Could not load categories.'
            console.error(e)
        }
}

// a burst of changes (a rush of orders) should cause one refetch, not one per order
function scheduleRefresh() {
        clearTimeout(refreshTimer)
        refreshTimer = setTimeout(() => {
            load()
            loadCategories()
        }, 500)
}

onMounted(async () => {
        menuConnection.on('MenuChanged', scheduleRefresh)
        menuConnection.onreconnected(() => {
            load()
            loadCategories()
        })

        try {
            await menuConnection.start()
        } catch (e) {
            console.error('Live menu unavailable', e)
        }

        await Promise.all([load(), loadCategories()])
})

onUnmounted(() => {
        clearTimeout(refreshTimer)
        menuConnection.stop()
})

function replaceItem(updated) {
        const index = items.value.findIndex(i => i.id === updated.id)
        if (index !== -1) items.value[index] = updated
}

// ---- categories ----

async function sendCategory(path, method, body) {
        if (categoryBusy.value) return null

        categoryBusy.value = true
        categoryError.value = ''

        try {
            const response = await authFetch(`/api/admin/categories${path}`, {
                method,
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify(body),
            })

            if (!response.ok) {
                categoryError.value = await readError(response, 'Could not save the category.')
                return null
            }
            return await response.json()
        } catch (e) {
            if (e.message !== 'Session expired') categoryError.value = 'Could not reach the server.'
            console.error(e)
            return null
        } finally {
            categoryBusy.value = false
        }
}

async function addCategory() {
        const saved = await sendCategory('', 'POST', { name: newCategory.value })
        if (!saved) return
        newCategory.value = ''
        await loadCategories()
}

function startRename(category) {
        renamingId.value = category.id
        renameText.value = category.name
        categoryError.value = ''
}

function cancelRename() {
        renamingId.value = null
}

async function saveRename(category) {
        const saved = await sendCategory(`/${category.id}`, 'PUT', { name: renameText.value })
        if (!saved) return
        renamingId.value = null
        await Promise.all([loadCategories(), load()])   // items show the category name too
}

async function toggleCategoryArchive(category) {
        if (!category.isArchived &&
            !confirm(`Archive "${category.name}"? Customers will no longer see it or its items.`)) return

        const saved = await sendCategory(`/${category.id}/archive`, 'PATCH', { isArchived: !category.isArchived })
        if (!saved) return
        await Promise.all([loadCategories(), load()])
}

// ---- quick toggles on items ----

async function patch(item, part, body) {
        if (busyId.value !== null) return

        busyId.value = item.id
        actionError.value = ''

        try {
            const response = await authFetch(`/api/admin/menu-items/${item.id}/${part}`, {
                method: 'PATCH',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify(body),
            })

            if (!response.ok) {
                actionError.value = await readError(response, 'Could not update the item.')
                return
            }
            replaceItem(await response.json())
        } catch (e) {
            if (e.message !== 'Session expired') actionError.value = 'Could not reach the server.'
            console.error(e)
        } finally {
            busyId.value = null
        }
}

function toggleAvailability(item) {
        return patch(item, 'availability', { isAvailable: !item.isAvailable })
}

function toggleArchive(item) {
        if (!item.isArchived && !confirm(`Archive "${item.name}"? Customers will no longer see it.`)) return
        return patch(item, 'archive', { isArchived: !item.isArchived })
}

// ---- stock ----

async function applyStock(item) {
        const value = stockDraft[item.id]
        if (value === '' || value === undefined || value === null || value < 0) return

        delete stockDraft[item.id]
        await patch(item, 'stock', { stock: Number(value) })
}

function stopTracking(item) {
        return patch(item, 'stock', { stock: null })
}

// ---- add / edit item form ----

function startAdd() {
        editingId.value = null
        form.value = emptyForm()
        formError.value = ''
        formOpen.value = true
}

function startEdit(item) {
        editingId.value = item.id
        form.value = {
            name: item.name,
            description: item.description ?? '',
            price: item.price,
            categoryId: item.categoryId,
            stock: item.stock ?? '',   // blank means "not tracked"
        }
        formError.value = ''
        formOpen.value = true
}

function closeForm() {
        formOpen.value = false
        editingId.value = null
        formError.value = ''
}

async function submit() {
        if (saving.value) return

        saving.value = true
        formError.value = ''
        const editing = editingId.value !== null

        // an empty number input gives '' under v-model.number; the API wants null for "not tracked"
        const stock = form.value.stock === '' || form.value.stock === null
            ? null
            : Number(form.value.stock)

        try {
            const response = await authFetch(
                editing ? `/api/admin/menu-items/${editingId.value}` : '/api/admin/menu-items',
                {
                    method: editing ? 'PUT' : 'POST',
                    headers: { 'Content-Type': 'application/json' },
                    body: JSON.stringify({
                        name: form.value.name,
                        description: form.value.description,
                        price: form.value.price,
                        categoryId: form.value.categoryId,
                        stock,
                    }),
                }
            )

            if (!response.ok) {
                formError.value = await readError(response, 'Could not save the item.')
                return
            }

            const saved = await response.json()
            if (editing) replaceItem(saved)
            else items.value.push(saved)
            closeForm()
            loadCategories()   // item counts changed
        } catch (e) {
            if (e.message !== 'Session expired') formError.value = 'Could not reach the server.'
            console.error(e)
        } finally {
            saving.value = false
        }
}
</script>

<template>
    <main>
        <StaffNav />
        <h1>Menu</h1>

        <div class="toolbar">
            <label>
                <input type="checkbox" v-model="showArchived" />
                Show archived
            </label>
            <button class="primary" @click="startAdd">Add item</button>
        </div>

        <section class="panel">
            <h2>Categories</h2>

            <form class="inline-form" @submit.prevent="addCategory">
                <input v-model="newCategory" required maxlength="50" placeholder="New category name" />
                <button type="submit" :disabled="categoryBusy">Add category</button>
            </form>

            <p v-if="categoryError" class="error">{{ categoryError }}</p>

            <ul class="category-list">
                <li v-for="c in visibleCategories" :key="c.id" :class="{ archived: c.isArchived }">
                    <form v-if="renamingId === c.id" class="inline-form" @submit.prevent="saveRename(c)">
                        <input v-model="renameText" required maxlength="50" />
                        <button type="submit" :disabled="categoryBusy">Save</button>
                        <button type="button" @click="cancelRename">Cancel</button>
                    </form>

                    <template v-else>
                        <span class="cat-name">{{ c.name }}</span>
                        <span class="muted">{{ c.itemCount }} {{ c.itemCount === 1 ? 'item' : 'items' }}</span>
                        <span v-if="c.isArchived" class="badge badge-archived">Archived</span>
                        <button @click="startRename(c)">Rename</button>
                        <button :disabled="categoryBusy" @click="toggleCategoryArchive(c)">
                            {{ c.isArchived ? 'Restore' : 'Archive' }}
                        </button>
                    </template>
                </li>
            </ul>
        </section>

        <p v-if="actionError" class="error">{{ actionError }}</p>

        <form v-if="formOpen" class="form" @submit.prevent="submit">
            <h2>{{ editingId === null ? 'Add item' : 'Edit item' }}</h2>

            <label>
                Name
                <input v-model="form.name" required maxlength="100" />
            </label>

            <label>
                Description
                <input v-model="form.description" maxlength="500" />
            </label>

            <label>
                Price
                <input v-model.number="form.price" type="number" step="0.01" min="0.01" required />
            </label>

            <label>
                Stock (leave blank to not track)
                <input v-model.number="form.stock" type="number" min="0" />
            </label>

            <label>
                Category
                <select v-model="form.categoryId" required>
                    <option :value="null" disabled>Choose a category</option>
                    <option v-for="c in selectableCategories" :key="c.id" :value="c.id">{{ c.name }}</option>
                </select>
            </label>

            <p v-if="formError" class="error">{{ formError }}</p>

            <div class="form-actions">
                <button type="submit" class="primary" :disabled="saving">
                    {{ saving ? 'Saving...' : 'Save' }}
                </button>
                <button type="button" @click="closeForm">Cancel</button>
            </div>
        </form>

        <p v-if="loading">Loading...</p>
        <p v-else-if="error" class="error">{{ error }}</p>
        <p v-else-if="visibleItems.length === 0">No items to show.</p>

        <div v-else class="table-wrap">
            <table>
                <thead>
                    <tr>
                        <th>Name</th>
                        <th>Category</th>
                        <th>Price</th>
                        <th>Stock</th>
                        <th></th>
                    </tr>
                </thead>
                <tbody>
                    <tr v-for="item in visibleItems" :key="item.id" :class="{ archived: item.isArchived }">
                        <td>
                            {{ item.name }}
                            <span v-if="item.isArchived" class="badge badge-archived">Archived</span>
                            <span v-if="!item.isAvailable" class="badge badge-soldout">Sold out</span>
                        </td>
                        <td>{{ item.categoryName }}</td>
                        <td>${{ item.price.toFixed(2) }}</td>
                        <td>
                            <span v-if="item.stock === null" class="muted">Not tracked</span>
                            <span v-else :class="{ zero: item.stock === 0, low: item.stock > 0 && item.stock <= 5 }">
                                {{ item.stock }}
                            </span>
                        </td>
                        <td class="row-actions">
                            <template v-if="!item.isArchived">
                                <button v-if="item.stock !== null"
                                        :disabled="busyId !== null"
                                        @click="stopTracking(item)">
                                    Untrack
                                </button>
                            </template>
                            <button @click="startEdit(item)">Edit</button>
                            <button v-if="!item.isArchived"
                                    :disabled="busyId !== null"
                                    @click="toggleAvailability(item)">
                                {{ item.isAvailable ? 'Mark sold out' : 'Mark available' }}
                            </button>
                            <button :disabled="busyId !== null" @click="toggleArchive(item)">
                                {{ item.isArchived ? 'Restore' : 'Archive' }}
                            </button>
                        </td>
                    </tr>
                </tbody>
            </table>
        </div>
    </main>
</template>

<style scoped>
    main {
        max-width: 1100px;
        margin: 0 auto;
        padding: 1rem;
    }

    .toolbar {
        display: flex;
        align-items: center;
        justify-content: space-between;
        margin-bottom: 1rem;
    }

    .error {
        color: #b00020;
    }

    .panel {
        padding: 1rem;
        margin-bottom: 1.5rem;
        background: #f5f5f5;
        border-radius: 8px;
    }

        .panel h2 {
            margin: 0 0 0.75rem;
            font-size: 1.1rem;
        }

    .inline-form {
        display: flex;
        flex-wrap: wrap;
        gap: 0.5rem;
        margin-bottom: 0.5rem;
    }

        .inline-form input {
            padding: 0.5rem;
            font-size: 1rem;
            border: 1px solid #bbb;
            border-radius: 6px;
        }

    .category-list {
        list-style: none;
        padding: 0;
        margin: 0;
    }

        .category-list li {
            display: flex;
            flex-wrap: wrap;
            align-items: center;
            gap: 0.5rem;
            padding: 0.4rem 0;
            border-bottom: 1px solid #ddd;
        }

            .category-list li.archived .cat-name {
                opacity: 0.55;
            }

    .cat-name {
        font-weight: 600;
        min-width: 140px;
    }

    .form {
        display: flex;
        flex-direction: column;
        gap: 0.75rem;
        max-width: 420px;
        padding: 1rem;
        margin-bottom: 1.5rem;
        background: #f5f5f5;
        border-radius: 8px;
    }

        .form h2 {
            margin: 0;
        }

        .form label {
            display: flex;
            flex-direction: column;
            gap: 0.25rem;
            font-weight: 600;
        }

        .form input,
        .form select {
            padding: 0.5rem;
            font-size: 1rem;
            border: 1px solid #bbb;
            border-radius: 6px;
        }

    .form-actions,
    .row-actions {
        display: flex;
        flex-wrap: wrap;
        align-items: center;
        gap: 0.5rem;
    }

    button {
        padding: 0.5rem 0.9rem;
        font-size: 0.95rem;
        border: 1px solid #bbb;
        border-radius: 8px;
        background: #fff;
        cursor: pointer;
    }

        button.primary {
            background: #1565c0;
            border-color: #1565c0;
            color: #fff;
            font-weight: 600;
        }

        button:disabled {
            opacity: 0.5;
            cursor: not-allowed;
        }

    .table-wrap {
        overflow-x: auto;
    }

    table {
        width: 100%;
        border-collapse: collapse;
    }

    th,
    td {
        padding: 0.6rem 0.5rem;
        text-align: left;
        border-bottom: 1px solid #ddd;
    }

    tr.archived td:not(.row-actions) {
        opacity: 0.55;
    }

    .badge {
        margin-left: 0.4rem;
        padding: 0.1rem 0.5rem;
        border-radius: 999px;
        font-size: 0.75rem;
        font-weight: 600;
    }

    .badge-archived {
        background: #e0e0e0;
        color: #444;
    }

    .badge-soldout {
        background: #ffe0b2;
        color: #e65100;
    }

    .muted {
        color: #888;
    }

    .zero {
        color: #b00020;
        font-weight: 700;
    }

    .low {
        color: #e65100;
        font-weight: 700;
    }

    .stock-input {
        width: 90px;
        padding: 0.4rem;
        border: 1px solid #bbb;
        border-radius: 6px;
    }
</style>