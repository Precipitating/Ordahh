<script setup>
import { ref, computed, onMounted } from 'vue'

defineProps({
        order: { type: Object, required: true },
        busy: Boolean,
        error: { type: String, default: '' },
})
const emit = defineEmits(['confirm', 'close'])

const reasons = [
        { value: 'CustomerChangedMind', label: 'Customer changed their mind' },
        { value: 'KitchenError', label: 'Kitchen error' },
        { value: 'OutOfStock', label: 'Item out of stock' },
        { value: 'WrongOrder', label: 'Wrong or mistaken order' },
        { value: 'Duplicate', label: 'Duplicate order' },
        { value: 'Other', label: 'Other (note required)' },
]

const reason = ref('')
const note = ref('')
const select = ref(null)

const valid = computed(() =>
        reason.value !== '' && (reason.value !== 'Other' || note.value.trim().length >= 3)
)

function submit() {
        if (!valid.value) return
        emit('confirm', { reason: reason.value, note: note.value.trim() || null })
}

onMounted(() => select.value?.focus())
</script>

<template>
    <div class="backdrop" @click.self="emit('close')" @keydown.esc="emit('close')">
        <div class="dialog card" role="dialog" aria-modal="true" aria-labelledby="cancel-title">
            <h3 id="cancel-title">Cancel order #{{ order.id }}?</h3>

            <p v-if="order.status === 'Preparing'" class="alert alert-warning">
                This order is already being prepared.
            </p>
            <p v-if="order.paidAt" class="alert alert-info">
                It was paid, so it will be refunded automatically.
            </p>

            <label class="field">
                Reason
                <select ref="select" v-model="reason">
                    <option value="" disabled>Choose a reason</option>
                    <option v-for="r in reasons" :key="r.value" :value="r.value">{{ r.label }}</option>
                </select>
            </label>

            <label class="field">
                Note {{ reason === 'Other' ? '(required)' : '(optional)' }}
                <textarea v-model="note" rows="3" maxlength="300"></textarea>
            </label>

            <p v-if="error" class="alert alert-error">{{ error }}</p>

            <div class="actions">
                <button @click="emit('close')">Keep order</button>
                <button class="btn-danger" :disabled="!valid || busy" @click="submit">
                    {{ busy ? 'Cancelling...' : 'Cancel order' }}
                </button>
            </div>
        </div>
    </div>
</template>

<style scoped>
    .backdrop {
        position: fixed;
        inset: 0;
        z-index: 50;
        display: grid;
        place-items: center;
        padding: var(--space-4);
        background: rgba(31, 35, 40, 0.5);
        backdrop-filter: blur(2px);
    }

    .dialog {
        display: grid;
        gap: var(--space-3);
        width: min(440px, 100%);
        padding: var(--space-5);
        box-shadow: var(--shadow);
    }

    h3 {
        margin: 0;
        font-size: 1.2rem;
    }

    .alert {
        margin: 0;
    }

    .actions {
        display: flex;
        justify-content: flex-end;
        gap: var(--space-2);
        margin-top: var(--space-2);
    }
</style>