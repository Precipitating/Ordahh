import { useRouter } from 'vue-router'
import { useCustomerStore } from '../stores/customer'
import { API_URL, SessionExpiredError } from '../api'

export function useCustomerApi() {
    const customer = useCustomerStore()
    const router = useRouter()

    async function customerFetch(path, options = {}) {
        const response = await fetch(`${API_URL}${path}`, {
            ...options,
            headers: {
                ...(options.headers ?? {}),
                Authorization: `Bearer ${customer.token}`,
            },
        })

        if (response.status === 401) {
            customer.logout()
            router.push({ path: '/account/login', query: { redirect: router.currentRoute.value.fullPath } })
            throw new SessionExpiredError()
        }
        return response
    }

    return { customerFetch }
}