import { Button, Code, Text } from "@mantine/core";
import { IconPlus } from "@tabler/icons-react";
import { useState } from "react";
import { useWatches } from "../api/queries";
import { AddWatchModal } from "../components/AddWatchModal";
import { PageHeader } from "../components/PageHeader";
import { QueryState } from "../components/QueryState";
import { WatchesTable } from "../components/WatchesTable";

/** Every watch: which pipeline watches which repository, whether it's working, and what it did last. */
export function WatchesPage() {
  const watches = useWatches();
  const [adding, setAdding] = useState(false);

  return (
    <>
      <PageHeader
        title="Watches"
        description="Pipelines that run on a repository's pull requests by themselves, while the dashboard is running."
        actions={
          <Button leftSection={<IconPlus size={16} />} onClick={() => setAdding(true)}>
            Watch a repository
          </Button>
        }
      />
      <QueryState query={watches}>
        {(data) => (
          <WatchesTable
            watches={data}
            empty={
              <>
                <Text fw={600}>No watches yet</Text>
                <Text size="sm" c="dimmed">
                  A watch runs a pipeline on a repository's new pull requests and pushes, without adding anything to the repository. Repositories you
                  own can also use the GitHub Action (<Code>action.yml</Code>).
                </Text>
              </>
            }
          />
        )}
      </QueryState>
      {adding && <AddWatchModal onClose={() => setAdding(false)} />}
    </>
  );
}
