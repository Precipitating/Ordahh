<script setup>
import { ref, computed } from 'vue'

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

const valid = computed(() =>
        reason.value !== '' && (reason.value !== 'Other' || note.value.trim().length >= 3)
)

function submit() {
        if (!valid.value) return
        emit('confirm', { reason: reason.value, note: note.value.trim() || null })
}
</script>

<template>
    <div class="backdrop" @click.self="emit('close')">
        <div class="dialog" role="dialog" aria-modal="true">
            <h3>Cancel order #{{ order.id }}?</h3>

            <p v-if="order.status === 'Preparing'" class="warn">This order is already being prepared.</p>
            <p v-if="order.paidAt" class="note">It was paid, so it will be refunded automatically.</p>

            <label>
                Reason
                <select v-model="reason">
                    <option value="" disabled>Choose a reason</option>
                    <option v-for="r in reasons" :key="r.value" :value="r.value">{{ r.label }}</option>
                </select>
            </label>

            <label>
                Note {{ reason === 'Other' ? '' : '(optional)' }}
                <textarea v-model="note" rows="3" maxlength="300"></textarea>
            </label>

            <p v-if="error" class="error">{{ error }}</p>

            <div class="actions">
                <button @click="emit('close')">Keep order</button>
                <button class="danger" :disabled="!valid || busy" @click="submit">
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
        background: rgba(0, 0, 0, 0.45);
        display: grid;
        place-items: center;
        z-index: 50;
    }

    .dialog {
        background: #fff;
        border-radius: 10px;
        padding: 1.25rem;
        width: min(420px, 92vw);
        display: grid;
        gap: 0.75rem;
    }

    h3 {
        margin: 0;
    }

    label {
        display: grid;
        gap: 0.25rem;
        font-weight: 600;
    }

    select, textarea {
        font: inherit;
        padding: 0.4rem 0.5rem;
    }

    .warn {
        color: #e65100;
        font-weight: 600;
        margin: 0;
    }

    .note {
        color: #555;
        margin: 0;
    }

    .error {
        color: #b00020;
        margin: 0;
    }

    .actions {
        display: flex;
        gap: 0.75rem;
        justify-content: flex-end;
    }

        .actions button {
            min-height: 44px;
            padding: 0.4rem 1rem;
            border-radius: 8px;
            cursor: pointer;
        }

    .danger {
        background: #b00020;
        color: #fff;
        border: none;
        font-weight: 600;
    }

        .danger:disabled {
            opacity: 0.5;
            cursor: not-allowed;
        }
</style>