<script setup>
import { ref, computed, watch, nextTick, onMounted, onUnmounted } from 'vue'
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
const nameInput = ref(null)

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

// put the cursor in the first field when the dialog opens
watch(formOpen, async (open) => {
            if (!open) return
            await nextTick()
            nameInput.value?.focus()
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
    <main class="staff">
        <StaffNav />

        <header class="page-head">
            <h1>Menu</h1>
            <div class="toolbar">
                <label class="check">
                    <input type="checkbox" v-model="showArchived" />
                    Show archived
                </label>
                <button class="btn-primary" @click="startAdd">Add item</button>
            </div>
        </header>

        <p v-if="actionError" class="alert alert-error">{{ actionError }}</p>

        <section class="card categories">
            <div class="section-head">
                <h2>Categories</h2>
                <form class="add-category" @submit.prevent="addCategory">
                    <input v-model="newCategory" required maxlength="50"
                           placeholder="New category name" aria-label="New category name" />
                    <button type="submit" :disabled="categoryBusy">Add category</button>
                </form>
            </div>

            <p v-if="categoryError" class="alert alert-error">{{ categoryError }}</p>
            <p v-if="visibleCategories.length === 0" class="muted">
                No categories yet. Add one to start building the menu.
            </p>

            <ul class="category-list">
                <li v-for="c in visibleCategories" :key="c.id" :class="{ archived: c.isArchived }">
                    <form v-if="renamingId === c.id" class="rename" @submit.prevent="saveRename(c)">
                        <input v-model="renameText" required maxlength="50" aria-label="Category name" />
                        <button type="submit" class="btn-primary btn-sm" :disabled="categoryBusy">Save</button>
                        <button type="button" class="btn-ghost btn-sm" @click="cancelRename">Cancel</button>
                    </form>

                    <template v-else>
                        <span class="cat-name">{{ c.name }}</span>
                        <span class="muted">{{ c.itemCount }} {{ c.itemCount === 1 ? 'item' : 'items' }}</span>
                        <span v-if="c.isArchived" class="badge">Archived</span>
                        <span class="spacer"></span>
                        <button class="btn-ghost btn-sm" @click="startRename(c)">Rename</button>
                        <button class="btn-ghost btn-sm" :disabled="categoryBusy" @click="toggleCategoryArchive(c)">
                            {{ c.isArchived ? 'Restore' : 'Archive' }}
                        </button>
                    </template>
                </li>
            </ul>
        </section>

        <h2 class="items-title">Items <span class="muted">({{ visibleItems.length }})</span></h2>

        <p v-if="loading" class="loading">Loading...</p>
        <p v-else-if="error" class="alert alert-error">{{ error }}</p>
        <p v-else-if="visibleItems.length === 0" class="card empty">
            No items yet. Use "Add item" to create the first one.
        </p>

        <div v-else class="table-wrap">
            <table>
                <thead>
                    <tr>
                        <th>Item</th>
                        <th>Category</th>
                        <th class="num">Price</th>
                        <th>Stock</th>
                        <th class="actions-col"></th>
                    </tr>
                </thead>
                <tbody>
                    <tr v-for="item in visibleItems" :key="item.id" :class="{ archived: item.isArchived }">
                        <td class="item-cell">
                            <strong>{{ item.name }}</strong>
                            <span v-if="item.isArchived" class="badge">Archived</span>
                            <span v-if="!item.isAvailable" class="badge badge-warning">Sold out</span>
                            <span v-if="item.description" class="muted desc">{{ item.description }}</span>
                        </td>
                        <td>{{ item.categoryName }}</td>
                        <td class="num">${{ item.price.toFixed(2) }}</td>
                        <td>
                            <span v-if="item.stock === null" class="muted">Not tracked</span>
                            <span v-else-if="item.stock === 0" class="badge badge-danger">Out</span>
                            <span v-else-if="item.stock <= 5" class="badge badge-warning">{{ item.stock }} left</span>
                            <span v-else>{{ item.stock }}</span>
                        </td>
                        <td class="row-actions">
                            <button class="btn-sm" @click="startEdit(item)">Edit</button>
                            <button v-if="!item.isArchived"
                                    class="btn-sm"
                                    :disabled="busyId !== null"
                                    @click="toggleAvailability(item)">
                                {{ item.isAvailable ? 'Mark sold out' : 'Mark available' }}
                            </button>
                            <button v-if="!item.isArchived && item.stock !== null"
                                    class="btn-ghost btn-sm"
                                    :disabled="busyId !== null"
                                    @click="stopTracking(item)">
                                Untrack
                            </button>
                            <button class="btn-ghost btn-sm" :disabled="busyId !== null" @click="toggleArchive(item)">
                                {{ item.isArchived ? 'Restore' : 'Archive' }}
                            </button>
                        </td>
                    </tr>
                </tbody>
            </table>
        </div>

        <!-- add / edit item -->
        <Transition name="fade">
            <div v-if="formOpen" class="modal-backdrop" @click.self="closeForm" @keydown.esc="closeForm">
                <form class="modal card" role="dialog" aria-modal="true" aria-labelledby="item-form-title"
                      @submit.prevent="submit">
                    <h2 id="item-form-title">{{ editingId === null ? 'Add item' : 'Edit item' }}</h2>

                    <label class="field">
                        Name
                        <input ref="nameInput" v-model="form.name" required maxlength="100" />
                    </label>

                    <label class="field">
                        Description
                        <input v-model="form.description" maxlength="500" />
                    </label>

                    <div class="row">
                        <label class="field">
                            Price
                            <input v-model.number="form.price" type="number" step="0.01" min="0.01" required />
                        </label>

                        <label class="field">
                            Stock (blank = not tracked)
                            <input v-model.number="form.stock" type="number" min="0" />
                        </label>
                    </div>

                    <label class="field">
                        Category
                        <select v-model="form.categoryId" required>
                            <option :value="null" disabled>Choose a category</option>
                            <option v-for="c in selectableCategories" :key="c.id" :value="c.id">{{ c.name }}</option>
                        </select>
                    </label>

                    <p v-if="formError" class="alert alert-error">{{ formError }}</p>

                    <div class="form-actions">
                        <button type="button" @click="closeForm">Cancel</button>
                        <button type="submit" class="btn-primary" :disabled="saving">
                            {{ saving ? 'Saving...' : 'Save' }}
                        </button>
                    </div>
                </form>
            </div>
        </Transition>
    </main>
</template>

<style scoped>
    .categories {
        margin-bottom: var(--space-5);
    }

    .section-head {
        display: flex;
        flex-wrap: wrap;
        align-items: center;
        justify-content: space-between;
        gap: var(--space-3);
        margin-bottom: var(--space-3);
    }

        .section-head h2 {
            margin: 0;
        }

    .add-category {
        display: flex;
        flex-wrap: wrap;
        gap: var(--space-2);
    }

    .category-list {
        margin: 0;
        padding: 0;
        list-style: none;
    }

        .category-list li {
            display: flex;
            flex-wrap: wrap;
            align-items: center;
            gap: var(--space-2);
            padding: var(--space-2) 0;
            border-top: 1px solid var(--border);
        }

            .category-list li.archived .cat-name {
                opacity: 0.55;
            }

    .cat-name {
        min-width: 140px;
        font-weight: 650;
    }

    .spacer {
        flex: 1;
    }

    .rename {
        display: flex;
        flex: 1;
        flex-wrap: wrap;
        align-items: center;
        gap: var(--space-2);
    }

    .items-title {
        margin: 0 0 var(--space-3);
    }

    .item-cell {
        display: grid;
        gap: 0.2rem;
        justify-items: start;
    }

        .item-cell .desc {
            max-width: 380px;
        }

    .actions-col {
        width: 1%;
    }

    .row-actions {
        display: flex;
        flex-direction: row;
        flex-wrap: nowrap;
        align-items: center;
        justify-content: flex-end;
        gap: var(--space-1);
        white-space: nowrap;
    }

    tr.archived td:not(.row-actions) {
        opacity: 0.55;
    }

    .modal-backdrop {
        position: fixed;
        inset: 0;
        z-index: 50;
        display: grid;
        place-items: center;
        padding: var(--space-4);
        overflow-y: auto;
        background: rgba(31, 35, 40, 0.5);
        backdrop-filter: blur(2px);
    }

    .modal {
        display: grid;
        gap: var(--space-3);
        width: min(480px, 100%);
        padding: var(--space-5);
        box-shadow: var(--shadow);
    }

        .modal h2 {
            margin: 0;
        }

        .modal .alert {
            margin: 0;
        }

    .row {
        display: grid;
        grid-template-columns: 1fr 1fr;
        gap: var(--space-3);
    }

    .form-actions {
        display: flex;
        justify-content: flex-end;
        gap: var(--space-2);
        margin-top: var(--space-2);
    }

    .fade-enter-active, .fade-leave-active {
        transition: opacity 0.2s;
    }

    .fade-enter-from, .fade-leave-to {
        opacity: 0;
    }
</style>