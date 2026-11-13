import { Alert, Center, List, Loader } from "@mantine/core";
import { IconAlertTriangle } from "@tabler/icons-react";
import type { ReactNode } from "react";
import { ApiRequestError } from "../api/client";

interface QueryStateProps<T> {
  query: { data: T | undefined; error: Error | null; isPending: boolean };
  children: (data: T) => ReactNode;
}

/** Shows a loader while a query is pending, the API's explanation if it failed, and the children once data arrives. */
export function QueryState<T>({ query, children }: QueryStateProps<T>) {
  if (query.isPending) {
    return (
      <Center py="xl">
        <Loader aria-label="Loading" />
      </Center>
    );
  }

  if (query.error || query.data === undefined) {
    const error = query.error;
    return (
      <Alert color="red" icon={<IconAlertTriangle />} title="Couldn't load this">
        {error?.message ?? "No data."}
        {error instanceof ApiRequestError && error.problems.length > 0 && (
          <List size="sm" mt="xs">
            {error.problems.map((p) => (
              <List.Item key={`${p.path}:${p.message}`}>
                {p.path ? `${p.path}: ` : ""}
                {p.message}
              </List.Item>
            ))}
          </List>
        )}
      </Alert>
    );
  }

  return <>{children(query.data)}</>;
}
