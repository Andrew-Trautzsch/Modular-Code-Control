import { Button, Group, Modal, Stack, Text } from "@mantine/core";
import { useEffect, useRef } from "react";
import { useBlocker } from "react-router";

/**
 * Asks before leaving a page with unsaved changes: a dialog for in-app navigation, the browser's own prompt for
 * closing or reloading the tab. Call `allowLeaving()` right before navigating away on purpose (after saving).
 */
export function useUnsavedChanges(dirty: boolean, what = "Your edit") {
  const leaving = useRef(false);
  const blocker = useBlocker(
    ({ currentLocation, nextLocation }) => dirty && !leaving.current && currentLocation.pathname !== nextLocation.pathname,
  );

  useEffect(() => {
    if (!dirty) return;
    const warn = (event: BeforeUnloadEvent) => event.preventDefault();
    window.addEventListener("beforeunload", warn);
    return () => window.removeEventListener("beforeunload", warn);
  }, [dirty]);

  const prompt = (
    <Modal opened={blocker.state === "blocked"} onClose={() => blocker.reset?.()} title="Discard your changes?">
      <Stack>
        <Text size="sm">{what} hasn't been saved. Leaving this page discards it.</Text>
        <Group justify="flex-end">
          <Button variant="default" onClick={() => blocker.reset?.()}>
            Keep editing
          </Button>
          <Button color="red" onClick={() => blocker.proceed?.()}>
            Discard
          </Button>
        </Group>
      </Stack>
    </Modal>
  );

  return {
    prompt,
    allowLeaving: () => {
      leaving.current = true;
    },
  };
}
