/**
 * A background AI job that finished with an error. Its message was written by
 * the server for the user, so pages show it as is.
 */
export class GenerationError extends Error {
  constructor(message: string) {
    super(message)
    this.name = 'GenerationError'
  }
}
